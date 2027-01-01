namespace WallstopStudios.DxAudio.Tests.Components
{
    using System;
    using NUnit.Framework;
    using UnityEngine;
    using WallstopStudios.DxAudio.Components;
    using WallstopStudios.DxAudio.Tests.Editor;

    /// <summary>Verifies <see cref="SfxEmitter"/> lifecycle triggers, filtering, option mapping, follow tracking, and stop/fade cleanup.</summary>
    [TestFixture]
    public sealed class SfxEmitterTests
    {
        private static AudioClip CreateClip(MadeObjects made, int samples = 8_000)
        {
            return made.Track(AudioClip.Create("emitter-clip", samples, 1, 8_000, stream: false));
        }

        private static SfxCue CreateCue(MadeObjects made, bool loop = false, string key = null, float spatialBlend = 0f, string context = null)
        {
            SfxVariant variant = new(new SfxVariantOptions(CreateClip(made)) { Context = context });
            return made.Track(
                SfxCue.Create(
                    new SfxCueOptions(new[] { variant })
                    {
                        Key = key,
                        Loop = loop,
                        MinimumIntervalSeconds = 0f,
                        SpatialBlend = spatialBlend,
                    }
                )
            );
        }

        private static SfxPlayer CreatePlayer(MadeObjects made, int voiceCount = 4, int loopingVoiceLimit = 2, params SfxCue[] cues)
        {
            SfxLibrary library = made.Track(SfxLibrary.Create(new SfxLibraryOptions(cues) { VoiceCount = voiceCount, LoopingVoiceLimit = loopingVoiceLimit }));
            SfxPlayer player = made.Track(new GameObject("sfx-player")).AddComponent<SfxPlayer>();
            player.Library = library;
            return player;
        }

        private static SfxEmitter CreateEmitter(MadeObjects made, SfxPlayer player, SfxEmitterTrigger triggerEvent = SfxEmitterTrigger.Manual)
        {
            SfxEmitter emitter = made.Track(new GameObject("sfx-emitter")).AddComponent<SfxEmitter>();
            emitter.Player = player;
            emitter.TriggerEvent = triggerEvent;
            return emitter;
        }

        [Test]
        public void TriggerPlaysCueByReferenceAndByKeyAndIgnoresUnconfiguredTargets()
        {
            using MadeObjects made = new();
            SfxCue directCue = CreateCue(made, key: "direct");
            SfxCue keyedCue = CreateCue(made, key: "keyed");
            SfxPlayer player = CreatePlayer(made, 4, 2, keyedCue);
            SfxEmitter emitter = CreateEmitter(made, player, SfxEmitterTrigger.Manual);

            Assert.That(emitter.TryTrigger(), Is.False);
            Assert.That(emitter.IsPlaying, Is.False);

            emitter.Cue = directCue;
            Assert.That(emitter.TryTrigger(), Is.True);
            Assert.That(emitter.IsPlaying, Is.True);
            Assert.That(emitter.TryStop(0f), Is.True);
            Assert.That(emitter.IsPlaying, Is.False);

            // Void Trigger() and Stop() support UnityEvent bindings directly.
            emitter.Trigger();
            Assert.That(emitter.IsPlaying, Is.True);
            emitter.Stop();
            Assert.That(emitter.IsPlaying, Is.False);

            emitter.Cue = null;
            emitter.CueKey = "keyed";
            Assert.That(emitter.TryTrigger(), Is.True);
            Assert.That(emitter.IsPlaying, Is.True);
            Assert.That(emitter.TryStop(0f), Is.True);

            emitter.CueKey = "missing-key";
            Assert.That(emitter.TryTrigger(), Is.False);
            Assert.That(player.DropCounts.notPlayable, Is.EqualTo(1));

            emitter.Player = null;
            emitter.Cue = directCue;
            Assert.That(emitter.TryTrigger(), Is.False);
        }

        [Test]
        public void LifecycleTriggersFireOnlyForTheirConfiguredEvent()
        {
            using MadeObjects made = new();
            SfxCue cue = CreateCue(made);
            SfxPlayer player = CreatePlayer(made, 4, 2);

            SfxEmitter onEnableEmitter = CreateEmitter(made, player, SfxEmitterTrigger.OnEnable);
            onEnableEmitter.Cue = cue;
            onEnableEmitter.HandleStart();
            Assert.That(onEnableEmitter.IsPlaying, Is.False);
            onEnableEmitter.HandleEnable();
            Assert.That(onEnableEmitter.IsPlaying, Is.True);
            onEnableEmitter.TryStop(0f);

            SfxEmitter startEmitter = CreateEmitter(made, player, SfxEmitterTrigger.Start);
            startEmitter.Cue = cue;
            startEmitter.HandleEnable();
            Assert.That(startEmitter.IsPlaying, Is.False);
            startEmitter.HandleStart();
            Assert.That(startEmitter.IsPlaying, Is.True);
            startEmitter.TryStop(0f);

            SfxEmitter manualEmitter = CreateEmitter(made, player, SfxEmitterTrigger.Manual);
            manualEmitter.Cue = cue;
            manualEmitter.HandleEnable();
            manualEmitter.HandleStart();
            Assert.That(manualEmitter.IsPlaying, Is.False);
        }

        [Test]
        public void TriggerAndCollisionEventsRespectLayerTagAndEnabledState()
        {
            using MadeObjects made = new();
            SfxCue cue = CreateCue(made);
            SfxPlayer player = CreatePlayer(made, 4, 2);

            GameObject matching = made.Track(new GameObject("matching"));
            matching.layer = 5;
            matching.tag = "Player";

            GameObject wrongLayer = made.Track(new GameObject("wrong-layer"));
            wrongLayer.layer = 4;
            wrongLayer.tag = "Player";

            GameObject wrongTag = made.Track(new GameObject("wrong-tag"));
            wrongTag.layer = 5;
            wrongTag.tag = "MainCamera";

            SfxEmitter triggerEmitter = CreateEmitter(made, player, SfxEmitterTrigger.OnTriggerEnter);
            triggerEmitter.Cue = cue;
            triggerEmitter.LayerMask = 1 << 5;
            triggerEmitter.RequiredTag = "Player";

            triggerEmitter.HandleCollisionEnter(matching);
            Assert.That(triggerEmitter.IsPlaying, Is.False);

            triggerEmitter.HandleTriggerEnter(wrongLayer);
            Assert.That(triggerEmitter.IsPlaying, Is.False);

            triggerEmitter.HandleTriggerEnter(wrongTag);
            Assert.That(triggerEmitter.IsPlaying, Is.False);

            triggerEmitter.enabled = false;
            triggerEmitter.HandleTriggerEnter(matching);
            Assert.That(triggerEmitter.IsPlaying, Is.False);

            triggerEmitter.enabled = true;
            triggerEmitter.HandleTriggerEnter(matching);
            Assert.That(triggerEmitter.IsPlaying, Is.True);
            triggerEmitter.TryStop(0f);

            SfxEmitter collisionEmitter = CreateEmitter(made, player, SfxEmitterTrigger.OnCollisionEnter);
            collisionEmitter.Cue = cue;
            collisionEmitter.LayerMask = 1 << 5;
            collisionEmitter.RequiredTag = "Player";

            collisionEmitter.HandleTriggerEnter(matching);
            Assert.That(collisionEmitter.IsPlaying, Is.False);

            collisionEmitter.HandleCollisionEnter(wrongLayer);
            Assert.That(collisionEmitter.IsPlaying, Is.False);

            collisionEmitter.HandleCollisionEnter(matching);
            Assert.That(collisionEmitter.IsPlaying, Is.True);
            collisionEmitter.TryStop(0f);
        }

        [Test]
        public void BuildPlayOptionsMapsAllConfiguredFieldsAndFollowTransform()
        {
            using MadeObjects made = new();
            SfxPlayer player = CreatePlayer(made, 4, 2);
            SfxEmitter emitter = CreateEmitter(made, player, SfxEmitterTrigger.Manual);
            emitter.transform.position = new Vector3(3f, 4f, 5f);

            SfxPlayOptions defaults = emitter.BuildPlayOptions();
            Assert.That(defaults.VolumeScale, Is.EqualTo(1f));
            Assert.That(defaults.PitchScale, Is.EqualTo(1f));
            Assert.That(defaults.PriorityOverride.HasValue, Is.False);
            Assert.That(defaults.VariantIndex.HasValue, Is.False);
            Assert.That(defaults.Context == null, Is.True);
            Assert.That(defaults.FollowTarget == null, Is.True);
            Assert.That(defaults.Position, Is.EqualTo(new Vector3(3f, 4f, 5f)));

            DspChainAsset chain = made.Track(DspChainAsset.Create(new DspChainOptions()));
            DspGraphAsset graph = made.Track(DspGraphAsset.Create(new DspGraphOptions()));

            emitter.FollowTransform = true;
            emitter.VolumeScale = 0.65f;
            emitter.PitchScale = 1.25f;
            emitter.PanStereo = -0.4f;
            emitter.LowPassHertz = 2_400f;
            emitter.PriorityOverride = SfxPriority.High;
            emitter.Context = "wood";
            emitter.DelaySeconds = 0.1f;
            emitter.FadeInSeconds = 0.2f;
            emitter.FadeInEase = MusicEase.OutQuad;
            emitter.VariantIndex = 0;
            emitter.Chain = chain;
            emitter.ChainMode = SfxDspOverrideMode.ReplaceCue;
            emitter.Graph = graph;
            emitter.GraphMode = SfxDspOverrideMode.BypassCue;

            SfxPlayOptions configured = emitter.BuildPlayOptions();
            Assert.That(configured.FollowTarget == emitter.transform, Is.True);
            Assert.That(configured.Position.HasValue, Is.False);
            Assert.That(configured.VolumeScale, Is.EqualTo(0.65f));
            Assert.That(configured.PitchScale, Is.EqualTo(1.25f));
            Assert.That(configured.PanStereo, Is.EqualTo(-0.4f));
            Assert.That(configured.LowPassHertz, Is.EqualTo(2_400f));
            Assert.That(configured.PriorityOverride, Is.EqualTo(SfxPriority.High));
            Assert.That(configured.Context, Is.EqualTo("wood"));
            Assert.That(configured.DelaySeconds, Is.EqualTo(0.1f));
            Assert.That(configured.FadeInSeconds, Is.EqualTo(0.2f));
            Assert.That(configured.FadeInEase, Is.EqualTo(MusicEase.OutQuad));
            Assert.That(configured.VariantIndex, Is.EqualTo(0));
            Assert.That(configured.Chain == chain, Is.True);
            Assert.That(configured.ChainMode, Is.EqualTo(SfxDspOverrideMode.ReplaceCue));
            Assert.That(configured.Graph == graph, Is.True);
            Assert.That(configured.GraphMode, Is.EqualTo(SfxDspOverrideMode.BypassCue));

            emitter.PriorityOverride = null;
            emitter.VariantIndex = null;
            emitter.Context = null;
            SfxPlayOptions cleared = emitter.BuildPlayOptions();
            Assert.That(cleared.PriorityOverride.HasValue, Is.False);
            Assert.That(cleared.VariantIndex.HasValue, Is.False);
            Assert.That(cleared.Context == null, Is.True);
        }

        [Test]
        public void FollowTransformMovesActiveSpatialVoiceWhenEmitterMoves()
        {
            using MadeObjects made = new();
            SfxCue spatialCue = CreateCue(made, loop: true, spatialBlend: 1f);
            SfxPlayer player = CreatePlayer(made, 4, 2);
            SfxEmitter emitter = CreateEmitter(made, player, SfxEmitterTrigger.Manual);
            emitter.Cue = spatialCue;
            emitter.FollowTransform = true;
            emitter.transform.position = new Vector3(1f, 2f, 3f);

            Assert.That(emitter.TryTrigger(), Is.True);
            AudioSource[] sources = player.GetComponentsInChildren<AudioSource>();
            AudioSource voice = sources[emitter.ActiveHandle.voice];
            Assert.That(voice.transform.position, Is.EqualTo(new Vector3(1f, 2f, 3f)));

            emitter.transform.position = new Vector3(9f, 10f, 11f);
            player.Tick(1f / 60f);
            Assert.That(voice.transform.position, Is.EqualTo(new Vector3(9f, 10f, 11f)));

            emitter.TryStop(0f);
        }

        [Test]
        public void LoopingCueReTriggersAtLoopLimitAndFadesOutOnDisableAndDestroy()
        {
            using MadeObjects made = new();
            SfxCue loopCue = CreateCue(made, loop: true, key: "hum");
            SfxCue oneShotCue = CreateCue(made, loop: false, key: "pop");
            SfxPlayer player = CreatePlayer(made, voiceCount: 4, loopingVoiceLimit: 1, loopCue, oneShotCue);
            SfxEmitter emitter = CreateEmitter(made, player, SfxEmitterTrigger.Manual);
            emitter.CueKey = "hum";
            emitter.FadeOutSeconds = 0.25f;
            emitter.FadeOutEase = MusicEase.Linear;

            Assert.That(emitter.TryTrigger(), Is.True);
            Assert.That(emitter.IsLoopHeld, Is.True);
            Assert.That(player.HeldVoiceCount, Is.EqualTo(1));

            // Re-triggering at loop limit 1 releases the emitter's own previous hold first.
            SfxVoiceHandle firstHandle = emitter.ActiveHandle;
            Assert.That(emitter.TryTrigger(), Is.True);
            Assert.That(emitter.ActiveHandle.Equals(firstHandle), Is.False);
            Assert.That(emitter.IsLoopHeld, Is.True);
            Assert.That(player.HeldVoiceCount, Is.EqualTo(1));

            // Switching to an unresolved CueKey reports a drop without stopping the active loop.
            emitter.CueKey = "does-not-exist";
            Assert.That(emitter.TryTrigger(), Is.False);
            Assert.That(player.DropCounts.notPlayable, Is.EqualTo(1));
            Assert.That(emitter.IsLoopHeld, Is.True);
            Assert.That(player.HeldVoiceCount, Is.EqualTo(1));

            // Switching from a looping cue to a one-shot releases the held loop before playing the one-shot.
            emitter.CueKey = "pop";
            Assert.That(emitter.TryTrigger(), Is.True);
            Assert.That(emitter.IsLoopHeld, Is.False);
            Assert.That(player.HeldVoiceCount, Is.Zero);
            emitter.TryStop(0f);

            // Disable with fade-out starts fading and immediately releases the loop hold; SfxPlayer stops the voice on the update after reaching zero.
            emitter.CueKey = "hum";
            Assert.That(emitter.TryTrigger(), Is.True);
            emitter.HandleDisable();
            Assert.That(player.HeldVoiceCount, Is.Zero);
            Assert.That(player.TryGetVoiceState(emitter.ActiveHandle.voice, out SfxVoiceState fadingState, out _), Is.True);
            Assert.That(fadingState.isFadingOut, Is.True);
            player.Tick(0.3f);
            player.Tick(0.01f);
            Assert.That(emitter.IsPlaying, Is.False);

            // Destroy always releases a held loop even if StopOnDestroy is false.
            emitter.StopOnDestroy = false;
            emitter.FadeOutSeconds = 0f;
            Assert.That(emitter.TryTrigger(), Is.True);
            Assert.That(player.HeldVoiceCount, Is.EqualTo(1));
            emitter.HandleDestroy();
            Assert.That(player.HeldVoiceCount, Is.Zero);
            Assert.That(emitter.IsPlaying, Is.False);
        }

        [Test]
        public void OneShotHonorsStopOnDisableAndStopOnDestroyFlagsAndSurvivesGonePlayer()
        {
            using MadeObjects made = new();
            SfxCue oneShot = CreateCue(made, loop: false);
            SfxPlayer player = CreatePlayer(made, 4, 2);
            SfxEmitter emitter = CreateEmitter(made, player, SfxEmitterTrigger.Manual);
            emitter.Cue = oneShot;
            emitter.StopOnDisable = false;
            emitter.StopOnDestroy = false;

            // Stopping with a non-finite fade duration or while waiting on a delay stops immediately and clears ActiveHandle.
            Assert.That(emitter.TryTrigger(), Is.True);
            Assert.That(emitter.TryStop(float.NaN), Is.True);
            Assert.That(emitter.ActiveHandle.Equals(SfxVoiceHandle.Invalid), Is.True);

            emitter.DelaySeconds = 1f;
            Assert.That(emitter.TryTrigger(), Is.True);
            Assert.That(emitter.TryStop(0.5f), Is.True);
            Assert.That(emitter.ActiveHandle.Equals(SfxVoiceHandle.Invalid), Is.True);
            emitter.DelaySeconds = 0f;

            Assert.That(emitter.TryTrigger(), Is.True);
            SfxVoiceHandle handle = emitter.ActiveHandle;
            emitter.HandleDisable();
            Assert.That(player.IsPlaying(handle), Is.True);

            emitter.HandleDestroy();
            Assert.That(player.IsPlaying(handle), Is.True);
            Assert.That(emitter.TryTrigger(), Is.False);
            player.Stop(handle);

            // Destroying the player before the emitter must not throw during cleanup.
            SfxEmitter orphan = CreateEmitter(made, player, SfxEmitterTrigger.Manual);
            orphan.Cue = oneShot;
            Assert.That(orphan.TryTrigger(), Is.True);
            made.DestroyNow(player.gameObject);
            Assert.DoesNotThrow(() =>
            {
                orphan.HandleDisable();
                orphan.HandleDestroy();
            });
        }

        [Test]
        public void UndefinedRequiredTagFailsFilterWithoutThrowing()
        {
            using MadeObjects made = new();
            SfxCue cue = CreateCue(made);
            SfxPlayer player = CreatePlayer(made, 4, 2);
            SfxEmitter emitter = CreateEmitter(made, player, SfxEmitterTrigger.OnTriggerEnter);
            emitter.Cue = cue;
            emitter.RequiredTag = "DxAudioUndefinedTag";

            GameObject actor = made.Track(new GameObject("actor"));
            Assert.DoesNotThrow(() =>
            {
                emitter.HandleTriggerEnter(actor);
                emitter.HandleTriggerEnter(actor);
            });
            Assert.That(emitter.IsPlaying, Is.False);

            emitter.RequiredTag = "Player";
            actor.tag = "Player";
            emitter.HandleTriggerEnter(actor);
            Assert.That(emitter.IsPlaying, Is.True);
            emitter.TryStop(0f);
        }

        [Test]
        public void ReentrantDisableOrPlayerSwapDuringTriggerNeverLeaksLoop()
        {
            using MadeObjects made = new();
            SfxCue loopCue = made.Track(
                SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(CreateClip(made)), new SfxVariant(CreateClip(made)) }) { Loop = true, MinimumIntervalSeconds = 0f })
            );
            SfxPlayer playerA = CreatePlayer(made, 4, 2);
            SfxPlayer playerB = CreatePlayer(made, 4, 2);

            // Control: enabled emitter keeps its held loop.
            SfxEmitter control = CreateEmitter(made, playerA, SfxEmitterTrigger.Manual);
            control.Cue = loopCue;
            Assert.That(control.TryTrigger(), Is.True);
            Assert.That(playerA.HeldVoiceCount, Is.EqualTo(1));
            control.TryStop(0f);

            // Callback disables the emitter during TryTrigger with StopOnDisable=true -> zero held voices.
            SfxEmitter disablingEmitter = CreateEmitter(made, playerA, SfxEmitterTrigger.Manual);
            disablingEmitter.Cue = loopCue;
            disablingEmitter.StopOnDisable = true;
            bool disabledCallbackRan = false;
            playerA.RandomFactory = _ => new CallbackRandom(() =>
            {
                disabledCallbackRan = true;
                disablingEmitter.enabled = false;
                disablingEmitter.HandleDisable();
            });
            Assert.That(disablingEmitter.TryTrigger(), Is.False);
            Assert.That(disabledCallbackRan, Is.True);
            Assert.That(playerA.HeldVoiceCount, Is.Zero);
            Assert.That(disablingEmitter.IsLoopHeld, Is.False);

            // Callback reassigns emitter.Player to playerB and attempts nested TryTrigger -> nested call is rejected, Stop releases loop on playerA, zero held on playerB.
            SfxEmitter swappingEmitter = CreateEmitter(made, playerA, SfxEmitterTrigger.Manual);
            swappingEmitter.Cue = loopCue;
            bool swapCallbackRan = false;
            bool nestedResult = true;
            playerA.RandomFactory = _ => new CallbackRandom(() =>
            {
                swapCallbackRan = true;
                swappingEmitter.Player = playerB;
                nestedResult = swappingEmitter.TryTrigger();
            });
            Assert.That(swappingEmitter.TryTrigger(), Is.True);
            Assert.That(swapCallbackRan, Is.True);
            Assert.That(nestedResult, Is.False);
            Assert.That(playerA.HeldVoiceCount, Is.EqualTo(1));
            Assert.That(playerB.HeldVoiceCount, Is.Zero);
            Assert.That(swappingEmitter.TryStop(0f), Is.True);
            Assert.That(playerA.HeldVoiceCount, Is.Zero);

            // Already-disabled emitter with StopOnDisable=true rejects TryTrigger without stealing a voice on a full pool.
            SfxPlayer singleVoicePlayer = CreatePlayer(made, voiceCount: 1, loopingVoiceLimit: 0);
            SfxCue lowCue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(CreateClip(made)) }) { Priority = SfxPriority.Low, MinimumIntervalSeconds = 0f }));
            SfxCue highCue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(CreateClip(made)) }) { Priority = SfxPriority.High, MinimumIntervalSeconds = 0f }));
            Assert.That(singleVoicePlayer.TryPlay(lowCue, out SfxVoiceHandle existingOneShot), Is.True);
            SfxEmitter disabledHigh = CreateEmitter(made, singleVoicePlayer, SfxEmitterTrigger.Manual);
            disabledHigh.Cue = highCue;
            disabledHigh.StopOnDisable = true;
            disabledHigh.enabled = false;
            Assert.That(disabledHigh.TryTrigger(), Is.False);
            Assert.That(singleVoicePlayer.IsPlaying(existingOneShot), Is.True);
            singleVoicePlayer.Stop(existingOneShot);

            // Inactive GameObject refuses looping cues even with StopOnDisable=false so never-activated GameObjects cannot leak loops.
            GameObject inactiveHost = made.Track(new GameObject("inactive-loop-host"));
            inactiveHost.SetActive(false);
            SfxEmitter inactiveLoopEmitter = inactiveHost.AddComponent<SfxEmitter>();
            inactiveLoopEmitter.Player = playerA;
            inactiveLoopEmitter.Cue = loopCue;
            inactiveLoopEmitter.StopOnDisable = false;
            Assert.That(inactiveLoopEmitter.TryTrigger(), Is.False);
            Assert.That(playerA.HeldVoiceCount, Is.Zero);
        }

        private sealed class CallbackRandom : ISfxRandom
        {
            private readonly Action _onNext;
            private bool _invoked;

            public CallbackRandom(Action onNext)
            {
                _onNext = onNext;
            }

            public double NextDouble()
            {
                if (!_invoked)
                {
                    _invoked = true;
                    _onNext();
                }

                return 0.5d;
            }
        }
    }
}
