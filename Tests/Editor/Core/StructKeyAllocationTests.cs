namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using NUnit.Framework;

    /// <summary>Struct keys must hash consistently and allocate nothing per call (#5, #207, #492, #518).</summary>
    /// <remarks>
    /// A lone null test on a type parameter compiles to a box. The JIT skips it in Release IL and runs it in Debug
    /// IL, which the Unity editor can compile. <c>run_checks.py</c> runs these on .NET in both, and Unity runs them
    /// in the editor's mode.
    /// </remarks>
    public sealed class StructKeyAllocationTests
    {
        private const int Calls = 1000;

        private static object _sink;

#if DEBUG && !UNITY_5_3_OR_NEWER
        private static bool IsNullWithoutTheFix<T>(T value)
        {
            if (value == null)
            {
                return true;
            }

            return false;
        }
#endif

#if !UNITY_5_3_OR_NEWER
        private static int _coldCalls;

        // Each cold method runs once, in one control, so the JIT compiles it on that call.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static void ColdInTheWindow()
        {
            ++_coldCalls;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static void ColdInTheFirstOfTwoWindows()
        {
            ++_coldCalls;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static void ColdInTheSecondOfTwoWindows()
        {
            ++_coldCalls;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static void ColdOnAnotherThreadInTheWarmUp()
        {
            ++_coldCalls;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static void ColdOnAnotherThreadInTheWindow()
        {
            ++_coldCalls;
        }

        // The loop makes the JIT optimize this fully on its first call, and the array never leaves it.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static int SumThroughALocalArray(int count)
        {
            int[] local = new int[1];
            for (int index = 0; index < count; ++index)
            {
                local[0] += index;
            }

            return local[0];
        }
#endif

        [TestCase(1, TestName = "The counter sees one allocation in a one-call window")]
        [TestCase(Calls, TestName = "The counter sees allocations in a many-call window")]
        public void TheCounterSeesAnAllocation(int calls)
        {
            Action allocate = static () => _sink = new object();
            allocate();

            long counted = AllocationCounter.Count(allocate, calls);

            Assert.That(counted, Is.Positive, "a counter that misses this allocation would pass every test here");
            Assert.That(_sink != null);
        }

#if !UNITY_5_3_OR_NEWER
        [Test]
        public void AWindowThatCompilesCodeFailsItsAllocationCheck()
        {
            AssertionException failure = Assert.Throws<AssertionException>(() => AllocationCounter.AssertNoAllocations(ColdInTheWindow, 1, "A cold call"));

            Assert.That(failure.Message, Does.Contain("the JIT compiled code on this thread"), "blind to compiles, the check would count runtime tables as allocations (#277)");
            Assert.That(failure.Message, Does.Contain(nameof(ColdInTheWindow)), "without the method's name, nobody knows what to warm (#477)");
        }

        [Test]
        public void SummedWindowsNameEachMethodThatTheyCompiled()
        {
            long counted = AllocationCounter.Count(ColdInTheFirstOfTwoWindows, 1, out long compiledFirst);
            counted += AllocationCounter.Count(ColdInTheSecondOfTwoWindows, 1, out long compiledSecond);

            AssertionException failure = Assert.Throws<AssertionException>(() => AllocationCounter.AssertNoAllocations(counted, compiledFirst + compiledSecond, "Two cold calls"));

            Assert.That(failure.Message, Does.Contain(nameof(ColdInTheFirstOfTwoWindows)));
            Assert.That(failure.Message, Does.Contain(nameof(ColdInTheSecondOfTwoWindows)));
        }

        [Test]
        public void TheTestHostNeverCompilesAWarmedMethodAgain()
        {
            Assert.That(
                AppContext.TryGetSwitch("System.Runtime.TieredCompilation", out bool tiered) && !tiered,
                Is.True,
                "tier-1 code can call a method that the warmed code inlined, which then compiles inside a window (#477), so the test project turns tiered compilation off"
            );
        }

        [Test]
        public void TheCounterIgnoresCodeThatAnotherThreadCompilesInsideTheWindow()
        {
            int[] flags = new int[2];
            System.Threading.ThreadStart[] colds = { ColdOnAnotherThreadInTheWarmUp, ColdOnAnotherThreadInTheWindow };
            System.Threading.Thread other = new(() =>
            {
                for (int round = 1; round <= 2; ++round)
                {
                    while (System.Threading.Volatile.Read(ref flags[0]) < round) { }

                    colds[round - 1]();
                    System.Threading.Volatile.Write(ref flags[1], round);
                }
            })
            {
                IsBackground = true,
            };
            other.Start();
            Action compileElsewhere = () =>
            {
                int round = flags[0] + 1;
                System.Threading.Volatile.Write(ref flags[0], round);
                while (System.Threading.Volatile.Read(ref flags[1]) < round) { }
            };
            int coldCallsBefore = _coldCalls;
            compileElsewhere();

            AllocationCounter.Count(compileElsewhere, 1, out long compiled);

            other.Join();
            Assert.That(_coldCalls - coldCallsBefore, Is.EqualTo(2), "the other thread ran both cold methods");
            Assert.That(compiled, Is.Zero, "the background tier-up thread compiles all the time, so counting other threads makes the check flaky");
        }

        [Test]
        public void TheTestHostRunsNoBackgroundCollection()
        {
            Assert.That(
                System.Runtime.GCSettings.LatencyMode,
                Is.EqualTo(System.Runtime.GCLatencyMode.Batch),
                "a background GC counts a thread's unused allocation tail as allocated (#277), so the test project turns concurrent collection off"
            );
            Assert.That(GC.GetGCMemoryInfo(GCKind.Background).Index, Is.Zero, "no background GC has run in this process");
        }

        [Test]
        public void TheCounterSeesAnAllocationThatNeverLeavesItsMethod()
        {
            Action sum = static () => _ = SumThroughALocalArray(4);
            sum();

            long counted = AllocationCounter.Count(sum, Calls);

            Assert.That(counted, Is.Positive, "Unity allocates this array; run through the test project, whose DxAudio.runsettings keeps .NET from putting it on the stack");
        }
#endif

#if DEBUG && !UNITY_5_3_OR_NEWER
        [Test]
        public void ADebugBuildStillRunsTheBoxThatTheseTestsGuardAgainst()
        {
            CueKey key = new(1);
            Assert.That(IsNullWithoutTheFix(key), Is.False);

            long counted = AllocationCounter.Count(() => _ = IsNullWithoutTheFix(key), Calls);

            Assert.That(counted, Is.Positive, "a JIT that skips this box leaves the Debug pass blind to #207; plant another control");
        }
#endif

        [Test]
        public void ComparingAndHashingSoundEffectValuesDoesNotAllocate()
        {
            SfxDropCounts counts = new(1, 2, 3, 4, 5);
            SfxVoiceState voice = new(true, true, false, SfxPriority.High, 1.25f, isPaused: true, isFadingOut: true);
            SfxVariation variation = new(true, -120f, 180f, -6f, -1f)
            {
                UseShuffle = true,
                UseLowPass = true,
                MinimumLowPassHertz = 500f,
                MaximumLowPassHertz = 16_000f,
            };

            AllocationCounter.AssertNoKeyAllocations(counts, 400233476);
            AllocationCounter.AssertNoKeyAllocations(voice, -1894629431);
            AllocationCounter.AssertNoKeyAllocations(variation, -1504869413);
        }

        [Test]
        public void MusicKeysHashTheirQuantizedValuesOrLeaseIdentity()
        {
            MusicAttenuation attenuation = new(0.5f, 1_000f, 100f);
            // FNV-1a over the quantized integers (5000, 2000, 200) or the 64-bit lease id and 32-bit issuer identity.
            Assert.That(attenuation.GetHashCode(), Is.EqualTo(1122063529));
            Assert.That(MusicDuckLease.None.GetHashCode(), Is.EqualTo(-499359051));
            Assert.That(MusicOverrideLease.None.GetHashCode(), Is.EqualTo(-499359051));
        }

        [Test]
        public void AStreamPositionAndGeneratorHashTheirOwnFields()
        {
            RandomStreamState state = new(1UL, 2UL, 3UL, 4UL, 0.5d);
            SfxXoshiro256StarStar generator = new(7UL);
            generator.Restore(in state);

            Assert.That(state.GetHashCode(), Is.EqualTo(-1177071508), "the words, Gaussian spare and null adapter");
            Assert.That(generator.GetHashCode(), Is.EqualTo(-87638650), "the seed and restored words");
        }

        [Test]
        public void CheckingAPlayAndResolvingItsSampleAllocateNothing()
        {
            const int Attempts = 100_000;
            const long Issued = (7L << 32) + 0x80000000L;
            SfxVoiceHandle current = new(1, int.MinValue, 7);
            SfxVoiceHandle stale = new(1, int.MinValue, 6);
            int resolved = 0;
            int refused = 0;
            void Seek()
            {
                if (current.Matches(Issued) && SfxVoiceSeek.TryResolve(0.125f, 0.125f, 2f, 8_000, 4_000, false, out int sample, out bool ended) && !ended && sample == 3_000)
                {
                    ++resolved;
                }
                if (!stale.Matches(Issued) && !current.Equals(stale) && current.GetHashCode() != stale.GetHashCode())
                {
                    ++refused;
                }
            }

            for (int warmup = 0; warmup < 16; ++warmup)
            {
                Seek();
            }
            resolved = 0;
            refused = 0;
            AllocationCounter.AssertNoAllocations(Seek, Attempts, "Voice identity, stale rejection and sample selection");
            Assert.That(resolved, Is.EqualTo(Attempts));
            Assert.That(refused, Is.EqualTo(Attempts));
        }

        [Test]
        public void HashingMusicAndStreamKeysDoesNotAllocate()
        {
            MusicAttenuation attenuation = new(0.5f, 1_000f, 100f);
            MusicDuckReasonTable<DuckReason> reasons = new(static _ => MusicDuckHolders.Many);
            MusicDuckStack stack = new();
            MusicDuckLease duck = stack.Take(reasons.Of(DuckReason.Dialogue), attenuation);
            MusicOverride<string> music = new();
            using MusicOverrideLease claim = music.Take("intro");
            SfxXoshiro256StarStar generator = new(7UL);
            RandomStreamState state = generator.Capture();
            RandomStreamState adapted = new(new object(), 0.5d);
            int[] hashes = new int[6];
            Action hash = () =>
            {
                hashes[0] = attenuation.GetHashCode();
                hashes[1] = duck.GetHashCode();
                hashes[2] = claim.GetHashCode();
                hashes[3] = generator.GetHashCode();
                hashes[4] = state.GetHashCode();
                hashes[5] = adapted.GetHashCode();
            };
            for (int warmup = 0; warmup < 8; ++warmup)
            {
                hash();
            }

            AllocationCounter.AssertNoAllocations(hash, 10_000, "Music and random-stream keys");
            Assert.That(stack.Release(duck), Is.True);
        }

        [TestCase("SfxThrottle.IsReady, double clock", TestName = "A struct key does not allocate in SfxThrottle.IsReady on a double clock")]
        [TestCase("SfxThrottle.IsReady, float clock", TestName = "A struct key does not allocate in SfxThrottle.IsReady on a float clock")]
        [TestCase("SfxThrottle.TryBegin, double clock", TestName = "A struct key does not allocate in SfxThrottle.TryBegin on a double clock")]
        [TestCase("SfxThrottle.TryBegin, float clock", TestName = "A struct key does not allocate in SfxThrottle.TryBegin on a float clock")]
        [TestCase("SfxThrottle.Forget", TestName = "A struct key does not allocate in SfxThrottle.Forget")]
        [TestCase("SfxSelection.TryNext", TestName = "A struct key does not allocate in SfxSelection.TryNext")]
        [TestCase("SfxSelection.TryFollow", TestName = "A struct key does not allocate in SfxSelection.TryFollow")]
        [TestCase("SfxSelection.Forget", TestName = "A struct key does not allocate in SfxSelection.Forget")]
        [TestCase("MusicDuckReasonTable.Of", TestName = "An enum key does not allocate in MusicDuckReasonTable.Of")]
        public void AStructKeyDoesNotAllocate(string call)
        {
            SfxThrottle<CueKey> throttle = new();
            SfxSelection<CueKey> selection = new();
            MusicDuckReasonTable<DuckReason> reasons = new(static _ => MusicDuckHolders.Many);
            CueKey footstep = new(1);
            CueKey pickup = new(2);
            double doubleClock = 1d;
            float floatClock = 1f;
            Assert.That(throttle.TryBegin(footstep, 0d, 0.05d), Is.True, "the key has a window to look up");
            Assert.That(selection.TryNext(pickup, 4, 0.5f, out _), Is.True, "the leader has a take to follow");
            Assert.That(reasons.Of(DuckReason.Dialogue) != null, "the key has a reason to look up, so the warm-up call takes the measured path");

            // Each call returns whether it took its working path; a TryBegin moves its clock a second, past the window.
            Func<bool> run = call switch
            {
                "SfxThrottle.IsReady, double clock" => () => throttle.IsReady(footstep, doubleClock, 0.05d),
                "SfxThrottle.IsReady, float clock" => () => throttle.IsReady(footstep, floatClock, 0.05f),
                "SfxThrottle.TryBegin, double clock" => () => throttle.TryBegin(footstep, ++doubleClock, 0.05d),
                "SfxThrottle.TryBegin, float clock" => () => throttle.TryBegin(footstep, ++floatClock, 0.05f),
                // A Forget returns nothing, and after the warm-up it finds no key; the null test runs first either way.
                "SfxThrottle.Forget" => () =>
                {
                    throttle.Forget(footstep);
                    return true;
                },
                "SfxSelection.TryNext" => () => selection.TryNext(footstep, 4, 0.5f, out _),
                "SfxSelection.TryFollow" => () => selection.TryFollow(footstep, pickup, 4, out _),
                "SfxSelection.Forget" => () =>
                {
                    selection.Forget(footstep);
                    return true;
                },
                "MusicDuckReasonTable.Of" => () => reasons.Of(DuckReason.Dialogue) != null,
                _ => throw new ArgumentOutOfRangeException(nameof(call), call, "No such call."),
            };
            int worked = 0;
            Action measured = () =>
            {
                if (run())
                {
                    ++worked;
                }
            };
            measured();
            Assert.That(worked, Is.EqualTo(1), "the warm-up call takes its working path");

            worked = 0;
            AllocationCounter.AssertNoAllocations(measured, Calls, call);

            Assert.That(worked, Is.EqualTo(Calls), "every measured call takes its working path");
        }

        private enum DuckReason
        {
            [Obsolete("Declare a reason; Unknown is what an unset value holds.", true)]
            Unknown = 0,

            Dialogue = 1,
        }

        private readonly struct CueKey : IEquatable<CueKey>
        {
            private readonly int _id;

            public CueKey(int id)
            {
                _id = id;
            }

            public bool Equals(CueKey other)
            {
                return _id == other._id;
            }

            public override bool Equals(object obj)
            {
                return obj is CueKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                DxAudioHashCode hash = new();
                hash.Add(_id);
                return hash.ToHashCode();
            }
        }
    }
}
