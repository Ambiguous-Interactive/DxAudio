namespace WallstopStudios.DxAudio
{
    using System;

    /// <summary>One signal generator: produces samples in place with no audio input.</summary>
    /// <remarks>
    /// Mirrors <see cref="DspEffect"/> so effects and sources share the same preparation, layout, and reset rules.
    /// <see cref="Process"/> overwrites <c>count</c> interleaved samples in place, takes no lock, writes no log, and
    /// allocates nothing. All heap storage is reserved inside <see cref="PrepareCore"/>.
    ///
    /// One-shot sources start inactive and report <see cref="IsActive"/> as <see langword="false"/> once their
    /// envelope and tail finish. <see cref="Trigger(int)"/> starts a one-shot at a sample offset inside the next
    /// rendered block. <see cref="SetSeed"/> drives every stochastic draw so the same seed always renders the same
    /// sound.
    /// </remarks>
    public abstract class DspSource
    {
        /// <summary>
        /// Deterministic fallback seed used by standalone sources until <see cref="SetSeed"/> or
        /// <see cref="DspRenderer"/> assigns a seed derived from the graph seed, the node path and the instance index.
        /// <see cref="SfxXoshiro256StarStar"/> expands this through splitmix64, so zero is a full-entropy seed.
        /// </summary>
        public const ulong DefaultSeed = 0UL;

        internal const string TriggerKey = "trigger";

        /// <summary>The name an inspector or diagnostic shows for this source.</summary>
        public abstract string DisplayName { get; }

        /// <summary>How many output frames of delay this source adds, for aligning parallel graph branches.</summary>
        public virtual int LatencySamples => 0;

        /// <summary>Whether this source is still producing audio. Continuous sources stay active; one-shots finish when silent.</summary>
        public virtual bool IsActive => true;

        /// <summary>The signal kind produced by this source's output port.</summary>
        public virtual DspPortKind OutputKind => DspPortKind.Audio;

        /// <summary>Number of self-describing parameters registered on this source.</summary>
        public virtual int ParameterCount => _parameters != null ? _parameters.Count : 0;

        /// <summary>The deterministic seed assigned to this source.</summary>
        public ulong Seed => _seed;

        internal DspParameterTable.SupportProbe ParameterRead;

        private ulong _seed = DefaultSeed;
        private DspParameterTable _parameters;

        protected DspSource()
        {
            RegisterWriteOnlyParameter(new DspParameterDescriptor(TriggerKey, "Trigger", 0f, 1f, 0f, DspParameterUnit.None, DspPortKind.Control, true), HandleDefaultTrigger);
        }

        /// <summary>Reserves whatever storage the source needs before it renders audio.</summary>
        /// <returns><see langword="false"/> for a nonpositive layout dimension or during a control callback that uses this source.</returns>
        public bool TryPrepare(int sampleRate, int maxBlockSize, int channels)
        {
            if (sampleRate <= 0 || maxBlockSize <= 0 || channels <= 0 || DspGraph.ControlScope.Uses(this))
            {
                return false;
            }

            PrepareCore(sampleRate, maxBlockSize, channels);
            return true;
        }

        /// <summary>Fills <paramref name="count"/> interleaved samples of <paramref name="buffer"/> in place.</summary>
        /// <remarks>
        /// Unlike <see cref="DspEffect.Process"/>, a generator overwrites the target slice rather than reading it.
        /// An invalid slice or mismatched channel count leaves <paramref name="buffer"/> untouched.
        /// </remarks>
        public abstract void Process(float[] buffer, int offset, int count, int channels);

        /// <summary>Clears oscillator, filter, envelope, and random-stream state so a reused voice starts cleanly.</summary>
        public virtual void Reset() { }

        /// <summary>Triggers the source immediately at frame zero of the next block.</summary>
        public void Trigger()
        {
            Trigger(0);
        }

        /// <summary>Schedules a trigger at <paramref name="sampleOffset"/> frames into the upcoming audio stream.</summary>
        public virtual void Trigger(int sampleOffset) { }

        /// <summary>Assigns the deterministic seed used by stochastic draws in this source.</summary>
        public void SetSeed(ulong seed)
        {
            _seed = seed;
            OnSeedChanged(seed);
        }

        /// <summary>Whether this source recognizes <paramref name="parameterKey"/> for parameter updates.</summary>
        public virtual bool SupportsParameter(string parameterKey)
        {
            if (string.IsNullOrWhiteSpace(parameterKey))
            {
                return false;
            }

            if (_parameters != null && _parameters.Contains(parameterKey))
            {
                return true;
            }

            if (!TryGetParameter(parameterKey, out float value))
            {
                return false;
            }

            ParameterRead.Record(parameterKey, value);
            return true;
        }

        /// <summary>Updates one named scalar parameter or fires a <c>trigger</c> event without allocating.</summary>
        /// <returns><see langword="false"/> when <paramref name="parameterKey"/> is unrecognized or <paramref name="value"/> is non-finite.</returns>
        public virtual bool TrySetParameter(string parameterKey, float value)
        {
            return _parameters != null && _parameters.TrySet(parameterKey, value);
        }

        /// <summary>Reads one named scalar parameter without allocating.</summary>
        /// <returns><see langword="false"/> when <paramref name="parameterKey"/> is unrecognized or write-only.</returns>
        public virtual bool TryGetParameter(string parameterKey, out float value)
        {
            if (_parameters != null && _parameters.TryGet(parameterKey, out value))
            {
                return true;
            }

            value = 0f;
            return false;
        }

        /// <summary>Reads the descriptor for the parameter at <paramref name="index"/> without allocating.</summary>
        public virtual bool TryGetParameterDescriptor(int index, out DspParameterDescriptor descriptor)
        {
            if (_parameters != null && _parameters.TryGetDescriptor(index, out descriptor))
            {
                return true;
            }

            descriptor = new();
            return false;
        }

        /// <summary>Reads the descriptor for <paramref name="parameterKey"/> without allocating.</summary>
        public virtual bool TryGetParameterDescriptor(string parameterKey, out DspParameterDescriptor descriptor)
        {
            if (_parameters != null && _parameters.TryGetDescriptor(parameterKey, out descriptor))
            {
                return true;
            }

            descriptor = new();
            return false;
        }

        /// <summary>Registers a readable and writable scalar parameter key once during construction.</summary>
        protected void RegisterParameter(string parameterKey, Func<float> getter, Action<float> setter)
        {
            if (_parameters == null)
            {
                _parameters = new DspParameterTable();
            }

            _parameters.Register(parameterKey, getter, setter);
        }

        /// <summary>Registers a self-describing readable and writable scalar parameter once during construction.</summary>
        protected void RegisterParameter(in DspParameterDescriptor descriptor, Func<float> getter, Action<float> setter)
        {
            if (_parameters == null)
            {
                _parameters = new DspParameterTable();
            }

            _parameters.Register(descriptor, getter, setter);
        }

        /// <summary>Registers a write-only parameter key (such as an edge trigger) once during construction.</summary>
        protected void RegisterWriteOnlyParameter(string parameterKey, Action<float> setter)
        {
            RegisterParameter(parameterKey, null, setter);
        }

        /// <summary>Registers a self-describing write-only parameter once during construction.</summary>
        protected void RegisterWriteOnlyParameter(in DspParameterDescriptor descriptor, Action<float> setter)
        {
            RegisterParameter(descriptor, null, setter);
        }

        /// <summary>Reserves the source's own storage for a layout that <see cref="TryPrepare"/> already accepted.</summary>
        protected abstract void PrepareCore(int sampleRate, int maxBlockSize, int channels);

        /// <summary>Notifies a subclass that <see cref="Seed"/> changed so it can re-seed its generator.</summary>
        protected virtual void OnSeedChanged(ulong seed) { }

        private void HandleDefaultTrigger(float value)
        {
            if (0f < value)
            {
                Trigger(0);
            }
        }
    }
}
