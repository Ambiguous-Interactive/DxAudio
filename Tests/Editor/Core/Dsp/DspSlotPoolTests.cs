namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using NUnit.Framework;

    public sealed class DspSlotPoolTests
    {
        [Test]
        public void TryRentSkipsBusyReleasedSlotAndReusesItAfterAudioBlockEnds()
        {
            DspSlotPool<FakeKey, FakeSlot> pool = new();
            FakeKey key = new("reverb");
            FakeSlot first = new();
            FakeSlot second = new();
            pool.AddWarmed(key, first);
            pool.AddWarmed(key, second);

            Assert.That(pool.TryRent(key, out FakeSlot rentedFirst), Is.True);
            Assert.That(rentedFirst, Is.SameAs(first));
            Assert.That(pool.LentCount, Is.EqualTo(1));

            // Simulate an audio block in flight on the first slot while the main thread returns it.
            first.BeginAudioBlock();
            Assert.That(first.IsBusy, Is.True);
            Assert.That(first.ActiveBlocks, Is.EqualTo(1));

            pool.Return(first);
            Assert.That(pool.LentCount, Is.Zero);
            Assert.That(first.IsLent, Is.False);

            // Renting now must skip the busy first slot and lend the idle second slot.
            Assert.That(pool.TryRent(key, out FakeSlot rentedSecond), Is.True);
            Assert.That(rentedSecond, Is.SameAs(second));
            Assert.That(pool.LentCount, Is.EqualTo(1));

            // With the second lent and the first still busy, TryRent must refuse to lend the first.
            Assert.That(pool.TryRent(key, out FakeSlot noneAvailable), Is.False);
            Assert.That(noneAvailable == null, Is.True);

            // Once the audio block completes, the first slot becomes reusable again.
            first.EndAudioBlock();
            Assert.That(first.IsBusy, Is.False);
            Assert.That(first.ActiveBlocks, Is.Zero);

            Assert.That(pool.TryRent(key, out FakeSlot reusedFirst), Is.True);
            Assert.That(reusedFirst, Is.SameAs(first));
            Assert.That(pool.LentCount, Is.EqualTo(2));

            pool.Return(rentedSecond);
            pool.Return(reusedFirst);
            Assert.That(pool.LentCount, Is.Zero);
        }

        [Test]
        public void AcquireVerifyPreventsConcurrentSlotOverlapUnderStress()
        {
            const int VoiceCount = 4;
            const int SlotBudget = 8;
            const int MainIterations = 25_000;

            DspSlotPool<FakeKey, FakeSlot> pool = new();
            FakeKey key = new("stress-chain");
            for (int index = 0; index < SlotBudget; ++index)
            {
                pool.AddWarmed(key, new FakeSlot());
            }

            FakeSlot[] attached = new FakeSlot[VoiceCount];
            int stopSignal = 0;
            int blocksProcessed = 0;
            int totalOverlaps = 0;
            using ManualResetEventSlim processedOneBlock = new(false);

            Task[] audioWorkers = new Task[VoiceCount];
            for (int voice = 0; voice < VoiceCount; ++voice)
            {
                int voiceIndex = voice;
                audioWorkers[voice] = Task.Run(() =>
                {
                    while (Volatile.Read(ref stopSignal) == 0)
                    {
                        FakeSlot slot = DspPoolSlot.Acquire(ref attached[voiceIndex], out _);
                        if (slot == null)
                        {
                            continue;
                        }

                        try
                        {
                            int concurrent = Interlocked.Increment(ref slot.ConcurrentUsers);
                            if (1 < concurrent)
                            {
                                Interlocked.Increment(ref slot.OverlapDetected);
                                Interlocked.Increment(ref totalOverlaps);
                            }

                            if (slot.ClearBeforeNextBlock())
                            {
                                slot.Reset();
                            }

                            Thread.SpinWait(16);
                            Interlocked.Decrement(ref slot.ConcurrentUsers);
                            if (Interlocked.Increment(ref blocksProcessed) == 1)
                            {
                                processedOneBlock.Set();
                            }
                        }
                        finally
                        {
                            slot.EndAudioBlock();
                        }
                    }
                });
            }

            try
            {
                for (int iteration = 0; iteration < MainIterations; ++iteration)
                {
                    int voiceIndex = iteration & (VoiceCount - 1);
                    FakeSlot previous = Interlocked.Exchange(ref attached[voiceIndex], null);
                    pool.Return(previous);

                    FakeSlot next;
                    if (!pool.TryRent(key, out next))
                    {
                        next = new FakeSlot();
                        pool.AddLent(key, next);
                    }

                    next.RequestClear();
                    Interlocked.Exchange(ref attached[voiceIndex], next);
                }

                _ = processedOneBlock.Wait(TimeSpan.FromSeconds(5));
            }
            finally
            {
                Volatile.Write(ref stopSignal, 1);
                Task.WaitAll(audioWorkers);
            }

            Assert.That(totalOverlaps, Is.Zero, "no pooled slot may be processed by two voices concurrently");
            Assert.That(blocksProcessed, Is.GreaterThan(0), "audio workers must have processed blocks during the stress run");

            for (int voice = 0; voice < VoiceCount; ++voice)
            {
                FakeSlot previous = Interlocked.Exchange(ref attached[voice], null);
                pool.Return(previous);
            }

            Assert.That(pool.LentCount, Is.Zero);
        }

        [Test]
        public void ReturnIgnoresStaleSlotsAfterClearAndGenerationBump()
        {
            DspSlotPool<FakeKey, FakeSlot> pool = new();
            FakeKey key = new("chain");
            FakeSlot stale = new();
            pool.AddWarmed(key, stale);
            Assert.That(pool.TryRent(key, out FakeSlot rented), Is.True);
            Assert.That(rented, Is.SameAs(stale));

            pool.Clear();
            Assert.That(pool.LentCount, Is.Zero);
            Assert.That(pool.TotalSlotCount, Is.Zero);

            // Returning a slot from before Clear must not underflow LentCount.
            pool.Return(stale);
            Assert.That(pool.LentCount, Is.Zero);
            Assert.That(stale.IsLent, Is.False);
        }

        [Test]
        public void RemoveBucketClearsRetainedSlotsAndLentCount()
        {
            DspSlotPool<FakeKey, FakeSlot> pool = new();
            FakeKey doomed = new("doomed");
            FakeKey kept = new("kept");
            FakeSlot lentSlot = new();
            FakeSlot idleSlot = new();
            FakeSlot keptSlot = new();

            pool.AddLent(doomed, lentSlot);
            pool.AddWarmed(doomed, idleSlot);
            pool.AddWarmed(kept, keptSlot);
            Assert.That(pool.TotalSlotCount, Is.EqualTo(3));
            Assert.That(pool.LentCount, Is.EqualTo(1));

            pool.RemoveBucket(doomed);
            Assert.That(pool.ContainsKey(doomed), Is.False);
            Assert.That(pool.GetSlotCount(doomed), Is.Zero);
            Assert.That(pool.TotalSlotCount, Is.EqualTo(1));
            Assert.That(pool.LentCount, Is.Zero);
            Assert.That(lentSlot.IsLent, Is.False);

            // Returning a removed slot must be ignored cleanly.
            pool.Return(lentSlot);
            Assert.That(pool.LentCount, Is.Zero);
            Assert.That(pool.ContainsKey(kept), Is.True);
        }

        [Test]
        public void WarmedTryRentReturnAndAcquireAllocateZeroBytes()
        {
            DspSlotPool<FakeKey, FakeSlot> pool = new();
            FakeKey keyA = new("a");
            FakeKey keyB = new("b");
            pool.AddWarmed(keyA, new FakeSlot());
            pool.AddWarmed(keyA, new FakeSlot());
            pool.AddWarmed(keyB, new FakeSlot());
            pool.AddWarmed(keyB, new FakeSlot());

            FakeSlot attached = null;

            void Cycle()
            {
                if (pool.TryRent(keyA, out FakeSlot slotA))
                {
                    slotA.RequestClear();
                    Interlocked.Exchange(ref attached, slotA);
                    FakeSlot acquired = DspPoolSlot.Acquire(ref attached, out _);
                    if (acquired != null)
                    {
                        _ = acquired.ClearBeforeNextBlock();
                        acquired.EndAudioBlock();
                    }

                    Interlocked.Exchange(ref attached, null);
                    pool.Return(slotA);
                }

                if (pool.TryRent(keyB, out FakeSlot slotB))
                {
                    slotB.RequestClear();
                    Interlocked.Exchange(ref attached, slotB);
                    FakeSlot acquired = DspPoolSlot.Acquire(ref attached, out _);
                    if (acquired != null)
                    {
                        _ = acquired.ClearBeforeNextBlock();
                        acquired.EndAudioBlock();
                    }

                    Interlocked.Exchange(ref attached, null);
                    pool.Return(slotB);
                }
            }

            Action run = Cycle;
            for (int warmup = 0; warmup < 256; ++warmup)
            {
                run();
            }

            AllocationCounter.AssertNoAllocations(run, 50_000, "Warmed DspSlotPool TryRent, Acquire, and Return");
        }

        [TestCase(2, TestName = "Pooling cuts stereo 16-voice 20-cue warm-up memory and instances by 8x")]
        [TestCase(6, TestName = "Pooling cuts 5.1 16-voice 20-cue warm-up memory and instances by 8x")]
        public void PoolingReducesMultiCueWarmupInstancesAndMemory(int channels)
        {
            const int Voices = 16;
            const int CueCount = 20;
            const int PooledSlotsPerCue = 2;
            const int SampleRate = 48_000;
            const int BlockSize = 1_024;

            static DspChain CreatePreparedDelayChain(int sampleRate, int blockSize, int width)
            {
                DspChain chain = new();
                chain.Add(
                    new DspDelay
                    {
                        DelaySeconds = 0.25f,
                        Feedback = 0.35f,
                        EchoLevel = 0.4f,
                    }
                );
                chain.Add(new DspLimiter { CeilingDecibels = -1f, LookaheadSeconds = 0.005f });
                Assert.That(chain.TryPrepare(sampleRate, blockSize, width), Is.True);
                return chain;
            }

            // Warm JIT for chain preparation before measuring allocations.
            _ = CreatePreparedDelayChain(SampleRate, BlockSize, 1);

            int legacyInstances = 0;
            long legacyAllocated = AllocationCounter.Count(
                () =>
                {
                    DspChain[] all = new DspChain[Voices * CueCount * channels];
                    int cursor = 0;
                    for (int voice = 0; voice < Voices; ++voice)
                    {
                        for (int cue = 0; cue < CueCount; ++cue)
                        {
                            for (int shape = 1; shape <= channels; ++shape)
                            {
                                all[cursor++] = CreatePreparedDelayChain(SampleRate, BlockSize, shape);
                            }
                        }
                    }

                    legacyInstances = cursor;
                    GC.KeepAlive(all);
                },
                1
            );

            int pooledInstances = 0;
            long pooledAllocated = AllocationCounter.Count(
                () =>
                {
                    DspSlotPool<FakeKey, PreparedChainSlot> pool = new();
                    for (int cue = 0; cue < CueCount; ++cue)
                    {
                        FakeKey key = new($"cue-{cue}");
                        for (int slotIndex = 0; slotIndex < PooledSlotsPerCue; ++slotIndex)
                        {
                            DspChain[] shapes = new DspChain[channels];
                            for (int shape = 1; shape <= channels; ++shape)
                            {
                                shapes[shape - 1] = CreatePreparedDelayChain(SampleRate, BlockSize, shape);
                                ++pooledInstances;
                            }

                            pool.AddWarmed(key, new PreparedChainSlot(shapes));
                        }
                    }

                    GC.KeepAlive(pool);
                },
                1
            );

            Assert.That(legacyInstances, Is.EqualTo(Voices * CueCount * channels));
            Assert.That(pooledInstances, Is.EqualTo(PooledSlotsPerCue * CueCount * channels));
            Assert.That(pooledInstances * 8, Is.EqualTo(legacyInstances));
            Assert.That(pooledAllocated, Is.LessThan(legacyAllocated / 4), "pooled warm-up must cut allocations substantially on multi-cue libraries");
            TestContext.Out.WriteLine(
                $"Core DSP warm-up ({Voices} voices x {CueCount} cues x {channels}ch): legacy {legacyInstances} instances ({legacyAllocated:N0} {AllocationCounter.Unit}) -> pooled {pooledInstances} instances ({pooledAllocated:N0} {AllocationCounter.Unit})."
            );
        }

        [Test]
        public void ASlotPutsBackTheAuthoredValueOfEveryParameterItChangedInEveryShape()
        {
            DspChain[] shapes = { FilterChain(1), FilterChain(2) };
            PreparedChainSlot slot = new(shapes);
            slot.NotePrepared();

            Assert.That(slot.TrySetParameter(0, "frequencyHz", 900f), Is.True);
            Assert.That(slot.TrySetParameter(0, "frequencyHz", 700f), Is.True);
            Assert.That(slot.TrySetParameter(1, "quality", 2f), Is.True);
            Assert.That(slot.TrySetParameter(0, "missing", 1f), Is.False);
            Assert.That(slot.ChangedParameterCount, Is.EqualTo(2), "a parameter is remembered once, and a refused key not at all");
            foreach (DspChain chain in shapes)
            {
                Assert.That(chain.TryGetParameter(0, "frequencyHz", out float frequency), Is.True);
                Assert.That(frequency, Is.EqualTo(700f), "every shape takes the latest change");
            }

            slot.RestoreAuthoredParameters();

            Assert.That(slot.ChangedParameterCount, Is.Zero);
            foreach (DspChain chain in shapes)
            {
                Assert.That(chain.TryGetParameter(0, "frequencyHz", out float frequency), Is.True);
                Assert.That(chain.TryGetParameter(1, "frequencyHz", out float untouched), Is.True);
                Assert.That(chain.TryGetParameter(1, "quality", out float quality), Is.True);
                Assert.That(frequency, Is.EqualTo(2_000f), "the value before the first change comes back, not a later one");
                Assert.That(untouched, Is.EqualTo(4_000f));
                Assert.That(quality, Is.EqualTo(0.7f).Within(1e-6f));
            }

            Action changeAndRestore = () =>
            {
                _ = slot.TrySetParameter(0, "frequencyHz", 800f);
                _ = slot.TrySetParameter(1, "quality", 1.5f);
                slot.RestoreAuthoredParameters();
            };
            for (int warm = 0; warm < 64; ++warm)
            {
                changeAndRestore();
            }

            AllocationCounter.AssertNoAllocations(changeAndRestore, 1_000, "a warmed slot changing and restoring parameters");

            static DspChain FilterChain(int channels)
            {
                DspChain chain = new();
                chain.Add(new DspFilter { FrequencyHz = 2_000f });
                chain.Add(new DspFilter { FrequencyHz = 4_000f, Quality = 0.7f });
                Assert.That(chain.TryPrepare(48_000, 256, channels), Is.True);
                return chain;
            }
        }

        [Test]
        public void ASlotWhoseShapeLostAnEffectPutsNothingBackRatherThanReachTheWrongEffect()
        {
            DspChain[] shapes = { FilterChain(1), FilterChain(2) };
            PreparedChainSlot slot = new(shapes);
            slot.NotePrepared();
            Assert.That(slot.TrySetParameter(0, "frequencyHz", 900f), Is.True);
            Assert.That(slot.ChangedParameterCount, Is.EqualTo(1));

            Assert.That(shapes[1].Remove(shapes[1][0]), Is.True);
            Assert.That(slot.TrySetParameter(1, "quality", 2f), Is.True, "a change still reaches every shape that has the effect");
            Assert.That(slot.ChangedParameterCount, Is.EqualTo(1), "a change after the edit is not remembered");

            slot.RestoreAuthoredParameters();

            Assert.That(slot.ChangedParameterCount, Is.Zero);
            Assert.That(shapes[1].TryGetParameter(0, "frequencyHz", out float moved), Is.True);
            Assert.That(moved, Is.EqualTo(4_000f), "the effect that moved to index 0 keeps its own value");
            Assert.That(shapes[0].TryGetParameter(0, "frequencyHz", out float kept), Is.True);
            Assert.That(kept, Is.EqualTo(900f), "nothing is written once an index can name another effect");

            static DspChain FilterChain(int channels)
            {
                DspChain chain = new();
                chain.Add(new DspFilter { FrequencyHz = 2_000f });
                chain.Add(new DspFilter { FrequencyHz = 4_000f, Quality = 0.7f });
                Assert.That(chain.TryPrepare(48_000, 256, channels), Is.True);
                return chain;
            }
        }

        [Test]
        public void AChangeThatThrowsPartWayStillPutsTheAuthoredValueBack()
        {
            ThrowingLevel mono = new();
            ThrowingLevel stereo = new() { Throws = true };
            PreparedChainSlot slot = new(new[] { LevelChain(mono, 1), LevelChain(stereo, 2) });
            slot.NotePrepared();

            Assert.Throws<InvalidOperationException>(() => slot.TrySetParameter(0, "level", 0.2f));
            Assert.That(mono.Level, Is.EqualTo(0.2f), "the first shape took the value before the second threw");
            Assert.That(slot.ChangedParameterCount, Is.EqualTo(1), "the authored value is kept for the shape that changed");

            stereo.Throws = false;
            slot.RestoreAuthoredParameters();

            Assert.That(mono.Level, Is.EqualTo(0.75f));
            Assert.That(stereo.Level, Is.EqualTo(0.75f));
            Assert.That(slot.TrySetParameter(0, "missing", 1f), Is.False);
            Assert.That(slot.ChangedParameterCount, Is.Zero, "a key that no shape takes is not remembered");

            static DspChain LevelChain(DspEffect effect, int channels)
            {
                DspChain chain = new();
                chain.Add(effect);
                Assert.That(chain.TryPrepare(48_000, 256, channels), Is.True);
                return chain;
            }
        }

        [TestCase(float.NaN, TestName = "A change of a NaN authored value lands and is not remembered")]
        [TestCase(float.PositiveInfinity, TestName = "A change of an infinite authored value lands and is not remembered")]
        public void AChangeOfAParameterWithNoFiniteValueLandsAndIsNotRemembered(float authored)
        {
            ThrowingLevel level = new(authored);
            DspChain chain = new();
            chain.Add(level);
            Assert.That(chain.TryPrepare(48_000, 256, 1), Is.True);
            PreparedChainSlot slot = new(new[] { chain });
            slot.NotePrepared();

            Assert.That(slot.TrySetParameter(0, "level", 0.2f), Is.True);
            Assert.That(slot.ChangedParameterCount, Is.Zero, "there is no finite value to put back");

            slot.RestoreAuthoredParameters();

            Assert.That(level.Level, Is.EqualTo(0.2f), "the change stays");
        }

        private sealed class FakeKey
        {
            public string Name { get; }

            public FakeKey(string name)
            {
                Name = name;
            }
        }

        private sealed class FakeSlot : DspPoolSlot
        {
            public int ResetCount { get; private set; }
            public int ConcurrentUsers;
            public int OverlapDetected;

            public override void Reset()
            {
                ++ResetCount;
            }

            protected override bool TryReadFirstShape(int node, int effect, string parameterKey, out float value)
            {
                value = 0f;
                return false;
            }

            protected override bool WriteEveryShape(int node, int effect, string parameterKey, float value)
            {
                return false;
            }

            protected override long ReadStructure()
            {
                return 0L;
            }
        }

        private sealed class PreparedChainSlot : DspPoolSlot
        {
            private readonly DspChain[] _shapes;

            public PreparedChainSlot(DspChain[] shapes)
            {
                _shapes = shapes;
            }

            public bool TrySetParameter(int effectIndex, string parameterKey, float value)
            {
                return SetEveryShape(-1, effectIndex, parameterKey, value);
            }

            public void NotePrepared()
            {
                NoteStructure();
            }

            public override void Reset()
            {
                foreach (DspChain chain in _shapes)
                {
                    chain.Reset();
                }
            }

            protected override bool TryReadFirstShape(int node, int effect, string parameterKey, out float value)
            {
                if (_shapes[0].TryGetParameter(effect, parameterKey, out float authored) && AudioMath.IsFinite(authored))
                {
                    value = authored;
                    return true;
                }

                value = 0f;
                return false;
            }

            protected override bool WriteEveryShape(int node, int effect, string parameterKey, float value)
            {
                bool updated = false;
                foreach (DspChain chain in _shapes)
                {
                    if (chain.TrySetParameter(effect, parameterKey, value))
                    {
                        updated = true;
                    }
                }

                return updated;
            }

            protected override long ReadStructure()
            {
                long structure = 0L;
                foreach (DspChain chain in _shapes)
                {
                    structure += chain.StructureVersion;
                }

                return structure;
            }
        }

        private sealed class ThrowingLevel : DspEffect
        {
            public override string DisplayName => "Throwing level";
            public bool Throws { get; set; }
            public float Level { get; private set; }

            public ThrowingLevel(float level = 0.75f)
            {
                Level = level;
            }

            public override bool TryGetParameter(string parameterKey, out float value)
            {
                value = Level;
                return string.Equals(parameterKey, "level", StringComparison.Ordinal);
            }

            public override bool TrySetParameter(string parameterKey, float value)
            {
                if (!string.Equals(parameterKey, "level", StringComparison.Ordinal))
                {
                    return false;
                }

                if (Throws)
                {
                    throw new InvalidOperationException("This shape refuses the value part way through a write.");
                }

                Level = value;
                return true;
            }

            public override void Process(float[] buffer, int offset, int count, int channels) { }

            protected override void PrepareCore(int sampleRate, int maxBlockSize, int channels) { }
        }
    }
}
