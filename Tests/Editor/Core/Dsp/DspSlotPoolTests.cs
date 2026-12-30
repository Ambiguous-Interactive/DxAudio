namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Collections.Generic;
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
        public void ASlotRestoresEveryShapeAfterAStageIsAppendedToOneShape()
        {
            DspChain[] shapes = { FilterChain(1), FilterChain(2) };
            PreparedChainSlot slot = new(shapes);
            slot.NotePrepared(6);
            Assert.That(slot.TrySetParameter(0, "frequencyHz", 900f), Is.True);
            Assert.That(slot.ChangedParameterCount, Is.EqualTo(1));

            // Appending a stage to stereo only changes structure without invalidating the changed instances.
            DspFilter appended = new() { FrequencyHz = 6_000f, Quality = 1.1f };
            shapes[1].Add(appended);

            slot.RestoreAuthoredParameters();

            Assert.That(slot.ChangedParameterCount, Is.Zero);
            foreach (DspChain chain in shapes)
            {
                Assert.That(chain.TryGetParameter(0, "frequencyHz", out float frequency), Is.True);
                Assert.That(frequency, Is.EqualTo(2_000f), "every shape returns to the authored value");
                Assert.That(chain.TryGetParameter(1, "frequencyHz", out float second), Is.True);
                Assert.That(second, Is.EqualTo(4_000f));
            }

            Assert.That(appended.FrequencyHz, Is.EqualTo(6_000f), "the appended stage is untouched");

            Action changeAndRestoreAfterAppend = () =>
            {
                _ = slot.TrySetParameter(0, "frequencyHz", 800f);
                slot.RestoreAuthoredParameters();
            };
            for (int warm = 0; warm < 64; ++warm)
            {
                changeAndRestoreAfterAppend();
            }

            AllocationCounter.AssertNoAllocations(changeAndRestoreAfterAppend, 1_000, "a warmed slot changing and restoring after an append");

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
        public void ASlotWhoseShapeLostAnEffectRestoresOtherShapesAndLeavesTheMovedEffectAlone()
        {
            DspChain[] shapes = { FilterChain(1), FilterChain(2) };
            PreparedChainSlot slot = new(shapes);
            slot.NotePrepared(6);
            Assert.That(slot.TrySetParameter(0, "frequencyHz", 900f), Is.True);
            Assert.That(slot.ChangedParameterCount, Is.EqualTo(1));

            Assert.That(shapes[1].Remove(shapes[1][0]), Is.True);
            Assert.That(slot.TrySetParameter(1, "quality", 2f), Is.True, "a change still reaches every shape that has index 1");
            Assert.That(slot.ChangedParameterCount, Is.EqualTo(2), "the change on the remaining shape is remembered");

            slot.RestoreAuthoredParameters();

            Assert.That(slot.ChangedParameterCount, Is.Zero);
            Assert.That(shapes[1].TryGetParameter(0, "frequencyHz", out float moved), Is.True);
            Assert.That(moved, Is.EqualTo(4_000f), "the effect that moved to index 0 keeps its own value");
            Assert.That(shapes[1].TryGetParameter(0, "quality", out float movedQuality), Is.True);
            Assert.That(movedQuality, Is.EqualTo(0.7f).Within(1e-6f), "the moved effect is untouched");
            Assert.That(shapes[0].TryGetParameter(0, "frequencyHz", out float restoredFrequency), Is.True);
            Assert.That(restoredFrequency, Is.EqualTo(2_000f), "the unedited shape restores its changed effect instance");
            Assert.That(shapes[0].TryGetParameter(1, "quality", out float restoredQuality), Is.True);
            Assert.That(restoredQuality, Is.EqualTo(0.7f).Within(1e-6f), "the post-edit change on the unedited shape restores too");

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
        public void ASlotRestoresAMovedEffectInstanceAndDivergedShapesIndependently()
        {
            DspChain[] shapes = { FilterChain(1), FilterChain(2) };
            PreparedChainSlot slot = new(shapes);
            slot.NotePrepared(6);

            // Change stage 1 before removing stage 0 in stereo so stage 1 shifts to index 0.
            Assert.That(slot.TrySetParameter(1, "frequencyHz", 1_100f), Is.True);
            Assert.That(shapes[1].Remove(shapes[1][0]), Is.True);
            // A follow-up change at index 0 now hits stage 0 in mono (2,000 Hz) and shifted stage 1 in stereo (already recorded at 4,000 Hz).
            Assert.That(slot.TrySetParameter(0, "frequencyHz", 750f), Is.True);

            slot.RestoreAuthoredParameters();

            Assert.That(shapes[0].TryGetParameter(0, "frequencyHz", out float monoFirst), Is.True);
            Assert.That(shapes[0].TryGetParameter(1, "frequencyHz", out float monoSecond), Is.True);
            Assert.That(shapes[1].TryGetParameter(0, "frequencyHz", out float stereoShifted), Is.True);
            Assert.That(monoFirst, Is.EqualTo(2_000f), "mono stage 0 returns to its own authored value");
            Assert.That(monoSecond, Is.EqualTo(4_000f), "mono stage 1 returns to its own authored value");
            Assert.That(stereoShifted, Is.EqualTo(4_000f), "stereo stage 1 restores to 4,000 Hz at its new index 0");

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
        public void AGraphSlotRestoresChainNodeEffectsByInstanceAcrossAppendAndRemove()
        {
            (DspGraph mono, int monoBranch) = BranchGraph(1);
            (DspGraph stereo, int stereoBranch) = BranchGraph(2);
            PreparedGraphSlot slot = new(new[] { mono, stereo });
            slot.NotePrepared(6);

            Assert.That(slot.TrySetParameter(monoBranch, 0, "frequencyHz", 900f), Is.True);
            Assert.That(stereo.TryGetChain(stereoBranch, out DspChain stereoChain), Is.True);
            DspFilter extra = new() { FrequencyHz = 6_500f };
            stereoChain.Add(extra);

            slot.RestoreAuthoredParameters();

            Assert.That(mono.TryGetChain(monoBranch, out DspChain monoChain), Is.True);
            Assert.That(monoChain.TryGetParameter(0, "frequencyHz", out float monoAfterAppend), Is.True);
            Assert.That(stereoChain.TryGetParameter(0, "frequencyHz", out float stereoAfterAppend), Is.True);
            Assert.That(monoAfterAppend, Is.EqualTo(2_000f));
            Assert.That(stereoAfterAppend, Is.EqualTo(2_000f));
            Assert.That(extra.FrequencyHz, Is.EqualTo(6_500f));

            // Now change effect 0 again, remove it from stereo only, and verify mono restores while stereo's moved effect stays.
            Assert.That(slot.TrySetParameter(monoBranch, 0, "frequencyHz", 850f), Is.True);
            Assert.That(stereoChain.Remove(stereoChain[0]), Is.True);

            slot.RestoreAuthoredParameters();

            Assert.That(monoChain.TryGetParameter(0, "frequencyHz", out float monoAfterRemove), Is.True);
            Assert.That(stereoChain.TryGetParameter(0, "frequencyHz", out float stereoMoved), Is.True);
            Assert.That(monoAfterRemove, Is.EqualTo(2_000f), "mono graph chain restores its effect instance");
            Assert.That(stereoMoved, Is.EqualTo(4_000f), "stereo graph chain leaves the moved effect untouched");

            static (DspGraph Graph, int BranchNode) BranchGraph(int channels)
            {
                DspGraph graph = new();
                DspChain input = new();
                DspChain branch = new();
                branch.Add(new DspFilter { FrequencyHz = 2_000f });
                branch.Add(new DspFilter { FrequencyHz = 4_000f });
                DspChain output = new();
                Assert.That(graph.TryAddNode(input, "in", out int inNode), Is.True);
                Assert.That(graph.TryAddNode(branch, "branch", out int branchNode), Is.True);
                Assert.That(graph.TryAddNode(output, "out", out int outNode), Is.True);
                Assert.That(graph.TryAddEdge(inNode, branchNode), Is.True);
                Assert.That(graph.TryAddEdge(branchNode, outNode), Is.True);
                Assert.That(graph.TryPrepare(48_000, 256, channels, inNode, outNode), Is.True);
                return (graph, branchNode);
            }
        }

        [Test]
        public void CopyLiveChangesToReplaysLiveValuesAndKeepsFreshAuthoredValuesForRestore()
        {
            // Chain slot carry-over across a channel layout change (stereo -> 5.1).
            DspChain[] oldChains = { FilterChain(1), FilterChain(2) };
            PreparedChainSlot oldSlot = new(oldChains);
            oldSlot.NotePrepared(6);
            Assert.That(oldSlot.TrySetParameter(0, "frequencyHz", 650f), Is.True);
            Assert.That(oldSlot.TrySetParameter(1, "quality", 2.2f), Is.True);

            DspChain[] newChains = { FilterChain(1), FilterChain(2), FilterChain(3), FilterChain(4), FilterChain(5), FilterChain(6) };
            PreparedChainSlot newSlot = new(newChains);
            newSlot.NotePrepared(6);
            oldSlot.CopyLiveChangesTo(newSlot);

            Assert.That(newSlot.ChangedParameterCount, Is.EqualTo(2));
            foreach (DspChain chain in newChains)
            {
                Assert.That(chain.TryGetParameter(0, "frequencyHz", out float freq), Is.True);
                Assert.That(chain.TryGetParameter(1, "quality", out float q), Is.True);
                Assert.That(freq, Is.EqualTo(650f), "live cutoff survives rebuild in every new shape");
                Assert.That(q, Is.EqualTo(2.2f).Within(1e-6f), "live quality survives rebuild in every new shape");
            }

            newSlot.RestoreAuthoredParameters();
            foreach (DspChain chain in newChains)
            {
                Assert.That(chain.TryGetParameter(0, "frequencyHz", out float freq), Is.True);
                Assert.That(chain.TryGetParameter(1, "quality", out float q), Is.True);
                Assert.That(freq, Is.EqualTo(2_000f), "later restore still returns to authored cutoff");
                Assert.That(q, Is.EqualTo(0.7f).Within(1e-6f), "later restore still returns to authored quality");
            }

            // Wired graph slot carry-over reads the live knob under the modulation wire.
            (DspGraph oldMono, int branchNode) = WiredGraph(1);
            (DspGraph oldStereo, _) = WiredGraph(2);
            PreparedGraphSlot oldGraphSlot = new(new[] { oldMono, oldStereo });
            oldGraphSlot.NotePrepared(6);

            // Process a block so the clock wire overwrites frequencyHz (>= 3,000 Hz) while saving the authored knob (1,000 Hz).
            oldMono.Process(new float[64], 0, 64, 1);
            Assert.That(oldGraphSlot.TrySetParameter(branchNode, 0, "frequencyHz", 800f), Is.True);
            // Process another block so the wire saves the live knob (800 Hz) and overwrites the effect to >= 3,000 Hz.
            oldMono.Process(new float[64], 0, 64, 1);
            Assert.That(oldMono.TryGetChain(branchNode, out DspChain oldBranch), Is.True);
            Assert.That(oldBranch.TryGetParameter(0, "frequencyHz", out float modulated), Is.True);
            Assert.That(modulated, Is.GreaterThanOrEqualTo(3_000f), "wire is actively driving the parameter");

            (DspGraph newMono, _) = WiredGraph(1);
            (DspGraph newStereo, _) = WiredGraph(2);
            PreparedGraphSlot newGraphSlot = new(new[] { newMono, newStereo });
            newGraphSlot.NotePrepared(6);
            oldGraphSlot.CopyLiveChangesTo(newGraphSlot);

            foreach (DspGraph graph in new[] { newMono, newStereo })
            {
                Assert.That(graph.TryGetChain(branchNode, out DspChain branch), Is.True);
                Assert.That(branch.TryGetParameter(0, "frequencyHz", out float carried), Is.True);
                Assert.That(carried, Is.EqualTo(800f).Within(1e-3f), "rebuild copies the live knob under the wire, not the wired sample");
            }

            newGraphSlot.RestoreAuthoredParameters();
            foreach (DspGraph graph in new[] { newMono, newStereo })
            {
                Assert.That(graph.TryGetChain(branchNode, out DspChain branch), Is.True);
                Assert.That(branch.TryGetParameter(0, "frequencyHz", out float restored), Is.True);
                Assert.That(restored, Is.EqualTo(1_000f).Within(1e-3f), "later restore returns to the authored knob");
            }

            static DspChain FilterChain(int channels)
            {
                DspChain chain = new();
                chain.Add(new DspFilter { FrequencyHz = 2_000f });
                chain.Add(new DspFilter { FrequencyHz = 4_000f, Quality = 0.7f });
                Assert.That(chain.TryPrepare(48_000, 256, channels), Is.True);
                return chain;
            }

            static (DspGraph Graph, int BranchNode) WiredGraph(int channels)
            {
                DspGraph graph = new();
                DspChain input = new();
                DspClock clock = new();
                DspChain branch = new();
                branch.Add(new DspFilter { FrequencyHz = 1_000f });
                DspChain output = new();
                Assert.That(graph.TryAddNode(input, "in", out int inNode), Is.True);
                Assert.That(graph.TryAddSource(clock, "clock", out int clockNode), Is.True);
                Assert.That(graph.TryAddNode(branch, "branch", out int branchIndex), Is.True);
                Assert.That(graph.TryAddNode(output, "out", out int outNode), Is.True);
                Assert.That(graph.TryAddEdge(inNode, branchIndex), Is.True);
                Assert.That(graph.TryAddModulationEdge(clockNode, branchIndex, "frequencyHz", 1f, 3_000f), Is.True);
                Assert.That(graph.TryAddEdge(branchIndex, outNode), Is.True);
                Assert.That(graph.TryPrepare(48_000, 256, channels, inNode, outNode), Is.True);
                return (graph, branchIndex);
            }
        }

        [TestCase(101)]
        [TestCase(202)]
        [TestCase(303)]
        public void RandomizedEditsChangesRestoresAndRebuildsMatchReferenceModel(int seed)
        {
            Random random = new(seed);
            const int Shapes = 3;
            const int Steps = 180;

            DspChain[] chains = BuildShapes(Shapes);
            PreparedChainSlot slot = new(chains);
            slot.NotePrepared(9);
            Dictionary<(DspEffect Effect, string Key), float> authored = RecordAuthored(chains);
            string[] keys = { "frequencyHz", "quality" };

            for (int step = 0; step < Steps; ++step)
            {
                int action = random.Next(10);
                if (action < 5)
                {
                    int maxCount = 0;
                    foreach (DspChain chain in chains)
                    {
                        if (maxCount < chain.Count)
                        {
                            maxCount = chain.Count;
                        }
                    }

                    if (0 < maxCount)
                    {
                        int effectIndex = random.Next(maxCount);
                        string key = keys[random.Next(keys.Length)];
                        float value = string.Equals(key, "frequencyHz", StringComparison.Ordinal) ? 200f + (random.Next(40) * 100f) : 0.5f + (random.Next(20) * 0.1f);
                        _ = slot.TrySetParameter(effectIndex, key, value);
                    }
                }
                else if (action == 5)
                {
                    int shape = random.Next(Shapes);
                    if (chains[shape].Count < 5)
                    {
                        DspFilter added = new() { FrequencyHz = 1_500f + (step * 5f), Quality = 0.85f };
                        chains[shape].Add(added);
                        authored[(added, "frequencyHz")] = added.FrequencyHz;
                        authored[(added, "quality")] = added.Quality;
                    }
                }
                else if (action == 6)
                {
                    int shape = random.Next(Shapes);
                    if (1 < chains[shape].Count)
                    {
                        int victim = random.Next(chains[shape].Count);
                        _ = chains[shape].Remove(chains[shape][victim]);
                    }
                }
                else if (action == 7)
                {
                    // Rebuild onto a fresh slot of another width, verify restore returns fresh authored values.
                    int rebuiltWidth = 1 + random.Next(6);
                    DspChain[] fresh = BuildShapes(rebuiltWidth);
                    PreparedChainSlot rebuilt = new(fresh);
                    rebuilt.NotePrepared(9);
                    slot.CopyLiveChangesTo(rebuilt);
                    rebuilt.RestoreAuthoredParameters();
                    for (int s = 0; s < rebuiltWidth; ++s)
                    {
                        Assert.That(fresh[s].TryGetParameter(0, "frequencyHz", out float f0), Is.True);
                        Assert.That(fresh[s].TryGetParameter(1, "frequencyHz", out float f1), Is.True);
                        Assert.That(fresh[s].TryGetParameter(2, "quality", out float q2), Is.True);
                        Assert.That(f0, Is.EqualTo(2_000f).Within(1e-4f));
                        Assert.That(f1, Is.EqualTo(4_000f).Within(1e-4f));
                        Assert.That(q2, Is.EqualTo(1.1f).Within(1e-4f));
                    }
                }
                else
                {
                    slot.RestoreAuthoredParameters();
                    Assert.That(slot.ChangedParameterCount, Is.Zero);
                    for (int s = 0; s < Shapes; ++s)
                    {
                        DspChain chain = chains[s];
                        for (int e = 0; e < chain.Count; ++e)
                        {
                            DspEffect effect = chain[e];
                            foreach (string key in keys)
                            {
                                Assert.That(chain.TryGetParameter(e, key, out float actual), Is.True);
                                Assert.That(authored.TryGetValue((effect, key), out float expected), Is.True);
                                Assert.That(actual, Is.EqualTo(expected).Within(1e-4f), $"seed {seed} step {step} shape {s} effect {e} {key}");
                            }
                        }
                    }

                    // Reset shapes periodically so both edited and unedited cycles run.
                    if (action == 9)
                    {
                        chains = BuildShapes(Shapes);
                        slot = new PreparedChainSlot(chains);
                        slot.NotePrepared(9);
                        authored = RecordAuthored(chains);
                    }
                }
            }

            static DspChain[] BuildShapes(int count)
            {
                DspChain[] result = new DspChain[count];
                for (int s = 0; s < count; ++s)
                {
                    DspChain chain = new();
                    chain.Add(new DspFilter { FrequencyHz = 2_000f, Quality = 0.7f });
                    chain.Add(new DspFilter { FrequencyHz = 4_000f, Quality = 0.9f });
                    chain.Add(new DspFilter { FrequencyHz = 6_000f, Quality = 1.1f });
                    Assert.That(chain.TryPrepare(48_000, 256, s + 1), Is.True);
                    result[s] = chain;
                }

                return result;
            }

            static Dictionary<(DspEffect Effect, string Key), float> RecordAuthored(DspChain[] shapes)
            {
                Dictionary<(DspEffect Effect, string Key), float> map = new();
                foreach (DspChain chain in shapes)
                {
                    foreach (DspEffect effect in chain)
                    {
                        Assert.That(effect.TryGetParameter("frequencyHz", out float freq), Is.True);
                        Assert.That(effect.TryGetParameter("quality", out float qual), Is.True);
                        map[(effect, "frequencyHz")] = freq;
                        map[(effect, "quality")] = qual;
                    }
                }

                return map;
            }
        }

        [TestCase(2, 1, 3, TestName = "Record memory per slot is measured for stereo 1-filter (3 params)")]
        [TestCase(2, 2, 6, TestName = "Record memory per slot is measured for stereo 2-filter (6 params)")]
        [TestCase(6, 2, 6, TestName = "Record memory per slot is measured for 5.1 2-filter (6 params)")]
        public void RecordMemoryPerSlotIsMeasured(int shapes, int stages, int parameters)
        {
            DspChain[] prepared = new DspChain[shapes];
            for (int s = 0; s < shapes; ++s)
            {
                DspChain chain = new();
                for (int stage = 0; stage < stages; ++stage)
                {
                    chain.Add(new DspFilter { FrequencyHz = 2_000f + (stage * 1_000f) });
                }

                Assert.That(chain.TryPrepare(48_000, 256, s + 1), Is.True);
                prepared[s] = chain;
            }

            // Warm JIT before measuring.
            Action allocate = () =>
            {
                PreparedChainSlot measured = new(prepared);
                measured.NotePrepared(parameters);
                GC.KeepAlive(measured);
            };
            allocate();

            long bytes = AllocationCounter.Count(allocate, 1);
            Assert.That(bytes, Is.GreaterThan(0L));
            TestContext.Out.WriteLine(
                $"DspPoolSlot record memory ({shapes} shapes x {stages} stages x {parameters} params): {bytes} {AllocationCounter.Unit} total slot+record allocation."
            );

            // First change after ReserveChanges must allocate 0 B (pre-sized _changed and _targets).
            PreparedChainSlot activeSlot = new(prepared);
            activeSlot.NotePrepared(parameters);
            Action setFirst = () => _ = activeSlot.TrySetParameter(0, "frequencyHz", 850f);
            setFirst();
            activeSlot.RestoreAuthoredParameters();

            activeSlot = new PreparedChainSlot(prepared);
            activeSlot.NotePrepared(parameters);
            AllocationCounter.AssertNoAllocations(setFirst, 1, "first live change after ReserveChanges");
        }

        [Test]
        public void ReadOnlyParameterRefusalRollsBackRecordedChangeAndEditedCopyMapsShiftedAndDuplicateEntries()
        {
            // 1. Read-only parameter: TryGetParameter succeeds (finite), TrySetParameter returns false -> must roll back.
            ThrowingLevel readOnly = new(0.5f) { RefuseSet = true };
            DspChain readOnlyChain = new();
            readOnlyChain.Add(readOnly);
            Assert.That(readOnlyChain.TryPrepare(48_000, 256, 1), Is.True);
            PreparedChainSlot readOnlySlot = new(new[] { readOnlyChain });
            readOnlySlot.NotePrepared(2);
            Assert.That(readOnlySlot.TrySetParameter(0, "level", 0.9f), Is.False);
            Assert.That(readOnlySlot.ChangedParameterCount, Is.Zero, "refused write rolls back the recorded entry");

            /*
                2. Structural edit removing stage 0 from both shapes shifts authored stage 1 into index 0.
                CopyLiveChangesTo maps that shifted instance back to authored stage 1 and leaves rebuilt stage 0
                untouched, while skipping runtime-added stages that have no authored counterpart.
            */
            DspChain[] shiftedShapes = { FilterChain(1), FilterChain(2) };
            PreparedChainSlot shifted = new(shiftedShapes);
            shifted.NotePrepared(6);
            for (int shape = 0; shape < shiftedShapes.Length; ++shape)
            {
                DspChain chain = shiftedShapes[shape];
                Assert.That(chain.Remove(chain[0]), Is.True);
                chain.Add(new DspFilter { FrequencyHz = 6_000f });
                Assert.That(chain.TryPrepare(48_000, 256, shape + 1), Is.True);
            }

            Assert.That(shifted.TrySetParameter(0, "frequencyHz", 700f), Is.True, "changes shifted authored stage 1");
            Assert.That(shifted.TrySetParameter(1, "frequencyHz", 950f), Is.True, "changes runtime-added stage");

            DspChain[] rebuiltShiftedShapes = { FilterChain(1), FilterChain(2) };
            PreparedChainSlot rebuiltShifted = new(rebuiltShiftedShapes);
            rebuiltShifted.NotePrepared(6);
            shifted.CopyLiveChangesTo(rebuiltShifted);

            foreach (DspChain chain in rebuiltShiftedShapes)
            {
                Assert.That(chain.TryGetParameter(0, "frequencyHz", out float stage0), Is.True);
                Assert.That(stage0, Is.EqualTo(2_000f), "authored stage 0 stays untouched when only shifted stage 1 changed");
                Assert.That(chain.TryGetParameter(1, "frequencyHz", out float stage1), Is.True);
                Assert.That(stage1, Is.EqualTo(700f), "shifted authored stage 1 carries to rebuilt stage 1, not stage 0 or runtime-added value");
            }

            // 3. Edited slot with two entries targeting the same authored stage 0: first entry wins in CopyLiveChangesTo.
            DspChain[] shapes = { FilterChain(1), FilterChain(2) };
            PreparedChainSlot edited = new(shapes);
            edited.NotePrepared(6);
            // Append an extra stage to stereo so ReadStructure() != _preparedStructure while both shapes still hold authored stage 0.
            shapes[1].Add(new DspFilter { FrequencyHz = 8_000f });
            Assert.That(shapes[1].TrySetParameter(0, "frequencyHz", 2_500f), Is.True);
            Assert.That(edited.TrySetParameter(0, "frequencyHz", 700f), Is.True);
            Assert.That(shapes[1].TrySetParameter(0, "frequencyHz", 1_900f), Is.True);
            Assert.That(edited.ChangedParameterCount, Is.EqualTo(2));

            DspChain[] rebuiltShapes = { FilterChain(1), FilterChain(2) };
            PreparedChainSlot rebuilt = new(rebuiltShapes);
            rebuilt.NotePrepared(6);
            edited.CopyLiveChangesTo(rebuilt);

            foreach (DspChain chain in rebuiltShapes)
            {
                Assert.That(chain.TryGetParameter(0, "frequencyHz", out float carried), Is.True);
                Assert.That(carried, Is.EqualTo(700f), "first recorded entry for an authored stage wins in CopyLiveChangesTo");
            }

            // 4. Graph chain node: removing stage 0 before changing shifted stage 1 carries to rebuilt stage 1 only.
            DspGraph[] graphShapes = { BuildTwoStageChainGraph(1, out int node0), BuildTwoStageChainGraph(2, out _) };
            PreparedGraphSlot editedGraph = new(graphShapes);
            editedGraph.NotePrepared(6);
            foreach (DspGraph graph in graphShapes)
            {
                Assert.That(graph.TryGetChain(node0, out DspChain chain), Is.True);
                Assert.That(chain.Remove(chain[0]), Is.True);
            }

            Assert.That(editedGraph.TrySetParameter(node0, 0, "frequencyHz", 620f), Is.True);

            DspGraph[] rebuiltGraphShapes = { BuildTwoStageChainGraph(1, out int rebuiltNode), BuildTwoStageChainGraph(2, out _) };
            PreparedGraphSlot rebuiltGraph = new(rebuiltGraphShapes);
            rebuiltGraph.NotePrepared(6);
            editedGraph.CopyLiveChangesTo(rebuiltGraph);

            foreach (DspGraph graph in rebuiltGraphShapes)
            {
                Assert.That(graph.TryGetChain(rebuiltNode, out DspChain chain), Is.True);
                Assert.That(chain.TryGetParameter(0, "frequencyHz", out float stage0), Is.True);
                Assert.That(stage0, Is.EqualTo(2_000f), "rebuilt graph chain stage 0 stays at authored value");
                Assert.That(chain.TryGetParameter(1, "frequencyHz", out float stage1), Is.True);
                Assert.That(stage1, Is.EqualTo(620f), "shifted graph chain stage 1 carries to rebuilt stage 1");
            }

            // 5. Duplicate effect instance in an unedited chain records its authored value once and restores cleanly.
            DspFilter sharedMono = new() { FrequencyHz = 2_200f };
            DspFilter sharedStereo = new() { FrequencyHz = 2_200f };
            DspChain dupMono = new();
            dupMono.Add(sharedMono);
            dupMono.Add(sharedMono);
            Assert.That(dupMono.TryPrepare(48_000, 256, 1), Is.True);
            DspChain dupStereo = new();
            dupStereo.Add(sharedStereo);
            dupStereo.Add(sharedStereo);
            Assert.That(dupStereo.TryPrepare(48_000, 256, 2), Is.True);
            PreparedChainSlot dupSlot = new(new[] { dupMono, dupStereo });
            dupSlot.NotePrepared(6);
            Assert.That(dupSlot.TrySetParameter(0, "frequencyHz", 900f), Is.True);
            Assert.That(dupSlot.TrySetParameter(1, "frequencyHz", 900f), Is.True);
            Assert.That(dupSlot.ChangedParameterCount, Is.EqualTo(1), "shared effect instance is recorded once");
            dupSlot.RestoreAuthoredParameters();
            Assert.That(sharedMono.FrequencyHz, Is.EqualTo(2_200f));
            Assert.That(sharedStereo.FrequencyHz, Is.EqualTo(2_200f));

            static DspChain FilterChain(int channels)
            {
                DspChain chain = new();
                chain.Add(new DspFilter { FrequencyHz = 2_000f });
                chain.Add(new DspFilter { FrequencyHz = 4_000f, Quality = 0.7f });
                Assert.That(chain.TryPrepare(48_000, 256, channels), Is.True);
                return chain;
            }

            static DspGraph BuildTwoStageChainGraph(int channels, out int chainNode)
            {
                DspGraph graph = new();
                DspChain input = new();
                DspChain output = new();
                Assert.That(graph.TryAddNode(input, "in", out int inNode), Is.True);
                Assert.That(graph.TryAddNode(FilterChain(channels), "branch", out chainNode), Is.True);
                Assert.That(graph.TryAddNode(output, "out", out int outNode), Is.True);
                Assert.That(graph.TryAddEdge(inNode, chainNode), Is.True);
                Assert.That(graph.TryAddEdge(chainNode, outNode), Is.True);
                Assert.That(graph.TryPrepare(48_000, 256, channels, inNode, outNode), Is.True);
                return graph;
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
            protected override int ShapeCount => 0;

            public int ConcurrentUsers;
            public int OverlapDetected;

            public override void Reset()
            {
                ++ResetCount;
            }

            protected override void CaptureAuthoredStages()
            {
                BeginAuthoredStages(0, hasNodes: false);
            }

            protected override object ResolveTarget(int shape, int node, int effect)
            {
                return null;
            }

            protected override bool TryReadShape(int shape, int node, int effect, string parameterKey, out float value)
            {
                value = 0f;
                return false;
            }

            protected override bool TryReadTarget(int shape, int node, int effect, object target, string parameterKey, out float value)
            {
                value = 0f;
                return false;
            }

            protected override bool TryWriteTarget(int shape, int node, int effect, object target, string parameterKey, float value)
            {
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
            protected override int ShapeCount => _shapes.Length;

            private readonly DspChain[] _shapes;

            public PreparedChainSlot(DspChain[] shapes)
            {
                _shapes = shapes;
            }

            public bool TrySetParameter(int effectIndex, string parameterKey, float value)
            {
                return SetEveryShape(-1, effectIndex, parameterKey, value);
            }

            public void NotePrepared(int reserveParameters = 0)
            {
                if (0 < reserveParameters)
                {
                    ReserveChanges(reserveParameters);
                }

                NoteStructure();
            }

            public override void Reset()
            {
                foreach (DspChain chain in _shapes)
                {
                    chain.Reset();
                }
            }

            protected override void CaptureAuthoredStages()
            {
                int stages = 0 < _shapes.Length ? _shapes[0].Count : 0;
                BeginAuthoredStages(stages, hasNodes: false);
                for (int effect = 0; effect < stages; ++effect)
                {
                    RecordAuthoredStage(effect, -1, effect);
                }
            }

            protected override object ResolveTarget(int shape, int node, int effect)
            {
                if (shape < 0 || _shapes.Length <= shape || effect < 0)
                {
                    return null;
                }

                DspChain chain = _shapes[shape];
                return effect < chain.Count ? chain[effect] : null;
            }

            protected override bool TryReadShape(int shape, int node, int effect, string parameterKey, out float value)
            {
                if (0 <= shape && shape < _shapes.Length && _shapes[shape].TryGetParameter(effect, parameterKey, out float authored) && AudioMath.IsFinite(authored))
                {
                    value = authored;
                    return true;
                }

                value = 0f;
                return false;
            }

            protected override bool TryReadTarget(int shape, int node, int effect, object target, string parameterKey, out float value)
            {
                if (0 <= shape && shape < _shapes.Length && target is DspEffect stage)
                {
                    DspChain chain = _shapes[shape];
                    int slot = chain.FindSlot(stage, effect);
                    if (0 <= slot && chain.TryGetParameter(slot, parameterKey, out float live) && AudioMath.IsFinite(live))
                    {
                        value = live;
                        return true;
                    }
                }

                value = 0f;
                return false;
            }

            protected override bool TryWriteTarget(int shape, int node, int effect, object target, string parameterKey, float value)
            {
                if (0 <= shape && shape < _shapes.Length && target is DspEffect stage)
                {
                    DspChain chain = _shapes[shape];
                    int slot = chain.FindSlot(stage, effect);
                    if (0 <= slot)
                    {
                        return chain.TrySetParameter(slot, parameterKey, value);
                    }
                }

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

        private sealed class PreparedGraphSlot : DspPoolSlot
        {
            protected override int ShapeCount => _shapes.Length;

            private readonly DspGraph[] _shapes;

            public PreparedGraphSlot(DspGraph[] shapes)
            {
                _shapes = shapes;
            }

            private static bool TryReadKnob(DspGraph graph, int node, int effect, string parameterKey, out float value)
            {
                if (effect < 0 && graph.TryGetSource(node, out DspSource source) && source.TryGetParameter(parameterKey, out float sourceLive))
                {
                    float knob = graph.UnmodulatedValue(node, null, parameterKey, sourceLive) ?? sourceLive;
                    if (AudioMath.IsFinite(knob))
                    {
                        value = knob;
                        return true;
                    }
                }
                else if (0 <= effect && graph.TryGetChain(node, out DspChain chain) && effect < chain.Count && chain.TryGetParameter(effect, parameterKey, out float chainLive))
                {
                    float knob = graph.UnmodulatedValue(node, chain[effect], parameterKey, chainLive) ?? chainLive;
                    if (AudioMath.IsFinite(knob))
                    {
                        value = knob;
                        return true;
                    }
                }

                value = 0f;
                return false;
            }

            public bool TrySetParameter(int node, int effectIndex, string parameterKey, float value)
            {
                return SetEveryShape(node, effectIndex, parameterKey, value);
            }

            public void NotePrepared(int reserveParameters = 0)
            {
                if (0 < reserveParameters)
                {
                    ReserveChanges(reserveParameters);
                }

                NoteStructure();
            }

            public override void Reset()
            {
                foreach (DspGraph graph in _shapes)
                {
                    graph.Reset();
                }
            }

            protected override void CaptureAuthoredStages()
            {
                if (_shapes.Length == 0 || !_shapes[0].IsPrepared)
                {
                    BeginAuthoredStages(0, hasNodes: true);
                    return;
                }

                DspGraph template = _shapes[0];
                int nodes = template.NodeCount;
                int total = 0;
                for (int node = 0; node < nodes; ++node)
                {
                    if (template.TryGetSource(node, out _))
                    {
                        ++total;
                    }
                    else if (template.TryGetChain(node, out DspChain chain))
                    {
                        total += chain.Count;
                    }
                }

                BeginAuthoredStages(total, hasNodes: true);
                int stage = 0;
                for (int node = 0; node < nodes; ++node)
                {
                    if (template.TryGetSource(node, out _))
                    {
                        RecordAuthoredStage(stage++, node, -1);
                    }
                    else if (template.TryGetChain(node, out DspChain chain))
                    {
                        int effects = chain.Count;
                        for (int effect = 0; effect < effects; ++effect)
                        {
                            RecordAuthoredStage(stage++, node, effect);
                        }
                    }
                }
            }

            protected override object ResolveTarget(int shape, int node, int effect)
            {
                if (shape < 0 || _shapes.Length <= shape)
                {
                    return null;
                }

                DspGraph graph = _shapes[shape];
                if (effect < 0)
                {
                    return graph.TryGetSource(node, out DspSource source) ? source : null;
                }

                return graph.TryGetChain(node, out DspChain chain) && effect < chain.Count ? chain[effect] : null;
            }

            protected override bool TryReadShape(int shape, int node, int effect, string parameterKey, out float value)
            {
                if (0 <= shape && shape < _shapes.Length)
                {
                    return TryReadKnob(_shapes[shape], node, effect, parameterKey, out value);
                }

                value = 0f;
                return false;
            }

            protected override bool TryReadTarget(int shape, int node, int effect, object target, string parameterKey, out float value)
            {
                if (0 <= shape && shape < _shapes.Length)
                {
                    DspGraph graph = _shapes[shape];
                    if (target is DspSource source && graph.TryGetSource(node, out DspSource current) && ReferenceEquals(current, source))
                    {
                        return TryReadKnob(graph, node, -1, parameterKey, out value);
                    }

                    if (target is DspEffect stage && graph.TryGetChain(node, out DspChain chain))
                    {
                        int slot = chain.FindSlot(stage, effect);
                        if (0 <= slot)
                        {
                            return TryReadKnob(graph, node, slot, parameterKey, out value);
                        }
                    }
                }

                value = 0f;
                return false;
            }

            protected override bool TryWriteTarget(int shape, int node, int effect, object target, string parameterKey, float value)
            {
                if (0 <= shape && shape < _shapes.Length)
                {
                    DspGraph graph = _shapes[shape];
                    if (target is DspSource source && graph.TryGetSource(node, out DspSource current) && ReferenceEquals(current, source))
                    {
                        return source.TrySetParameter(parameterKey, value);
                    }

                    if (target is DspEffect stage && graph.TryGetChain(node, out DspChain chain))
                    {
                        int slot = chain.FindSlot(stage, effect);
                        if (0 <= slot)
                        {
                            return chain.TrySetParameter(slot, parameterKey, value);
                        }
                    }
                }

                return false;
            }

            protected override bool WriteEveryShape(int node, int effect, string parameterKey, float value)
            {
                bool updated = false;
                foreach (DspGraph graph in _shapes)
                {
                    if (graph.TryGetSource(node, out DspSource source) && source.TrySetParameter(parameterKey, value))
                    {
                        updated = true;
                    }
                    else if (graph.TryGetChain(node, out DspChain chain) && chain.TrySetParameter(effect, parameterKey, value))
                    {
                        updated = true;
                    }
                }

                return updated;
            }

            protected override long ReadStructure()
            {
                long graphs = 0L;
                long chains = 0L;
                foreach (DspGraph graph in _shapes)
                {
                    graphs += graph.StructureVersion;
                    int nodes = graph.NodeCount;
                    for (int node = 0; node < nodes; ++node)
                    {
                        if (graph.TryGetChain(node, out DspChain chain))
                        {
                            chains += chain.StructureVersion;
                        }
                    }
                }

                return (graphs << 32) ^ chains;
            }
        }

        private sealed class ThrowingLevel : DspEffect
        {
            public override string DisplayName => "Throwing level";
            public bool Throws { get; set; }
            public bool RefuseSet { get; set; }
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
                if (RefuseSet || !string.Equals(parameterKey, "level", StringComparison.Ordinal))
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
