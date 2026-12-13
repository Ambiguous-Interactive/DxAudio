namespace WallstopStudios.DxAudio.Samples
{
    using UnityEngine;

    /// <summary>Compare the decay of two drum presets on the same beat.</summary>
    [AddComponentMenu("Wallstop Studios/DxAudio/Samples/Synthesis Demo")]
    public sealed class SynthesisDemo : MonoBehaviour
    {
        private static readonly string BeatDescription = $"120 BPM     /     16 steps     /     Seed {DrumGroove.Seed}";
        private readonly DspStepSequencer _kick = new();
        private readonly DspStepSequencer _snare = new();
        private readonly DspStepSequencer _hat = new();
        private AudioSource _player;
        private AudioClip _tight;
        private AudioClip _open;
        private string _error;
        private GUIStyle _title;
        private GUIStyle _label;

        private static AudioClip MakeLoop(bool open, out string error)
        {
            if (!DrumGroove.TryRender(open, DrumGroove.Seed, out float[] pcm, out error))
            {
                return null;
            }

            AudioClip clip = AudioClip.Create(open ? "Open" : "Tight", pcm.Length, 1, DrumGroove.SampleRate, false);
            if (clip != null && clip.SetData(pcm, 0))
            {
                return clip;
            }

            Destroy(clip);
            error = "Unity could not create the drum clip.";
            return null;
        }

        private static void Fill(Rect bounds, Color color)
        {
            Color previous = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(bounds, Texture2D.whiteTexture);
            GUI.color = previous;
        }

        private void Start()
        {
            _player = gameObject.AddComponent<AudioSource>();
            _player.playOnAwake = false;
            _player.loop = true;
            if (
                !_kick.TrySetPattern(DrumGroove.Kick)
                || !_snare.TrySetPattern(DrumGroove.Snare)
                || !_hat.TrySetPattern(DrumGroove.Hat)
                || _kick.StepCount != 16
                || _snare.StepCount != 16
                || _hat.StepCount != 16
            )
            {
                _error = "Check the patterns in DrumGroove.cs. Use 16 steps per row.";
                Debug.LogError(_error, this);
                return;
            }
            _tight = MakeLoop(false, out _error);
            if (_tight != null)
            {
                _open = MakeLoop(true, out _error);
            }
            if (_open == null)
            {
                Debug.LogError(_error, this);
                return;
            }

            Play(_tight);
        }

        private void OnDestroy()
        {
            Destroy(_tight);
            Destroy(_open);
        }

        private void Play(AudioClip clip)
        {
            _player.Stop();
            _player.clip = clip;
            _player.Play();
        }

        private void Row(float y, string name, DspStepSequencer pattern, int current, Color color)
        {
            GUI.Label(new Rect(32f, y, 80f, 28f), name, _label);
            for (int step = 0; step < 16; ++step)
            {
                float x = 120f + step * 35f;
                Color tile = 0f < pattern.GetStep(step) ? color : new Color(0.17f, 0.20f, 0.24f);
                Fill(new Rect(x, y, 29f, 28f), tile);
                if (step == current)
                {
                    Fill(new Rect(x, y + 30f, 29f, 3f), Color.white);
                }
            }
        }

        private void OnGUI()
        {
            if (_player == null)
            {
                return;
            }

            _title ??= new GUIStyle(GUI.skin.label) { fontSize = 30, fontStyle = FontStyle.Bold };
            _label ??= new GUIStyle(GUI.skin.label) { fontSize = 17, alignment = TextAnchor.MiddleLeft };
            Matrix4x4 original = GUI.matrix;
            float scale = Mathf.Min(Screen.width / 720f, Screen.height / 400f);
            Vector3 center = new((Screen.width - 720f * scale) * 0.5f, (Screen.height - 400f * scale) * 0.5f, 0f);
            GUI.matrix = Matrix4x4.TRS(center, Quaternion.identity, new Vector3(scale, scale, 1f));
            try
            {
                Fill(new Rect(0f, 0f, 720f, 400f), new Color(0.08f, 0.10f, 0.13f));
                GUI.Label(new Rect(32f, 24f, 500f, 48f), "Drum synthesis", _title);
                if (_open == null)
                {
                    GUI.Label(new Rect(32f, 80f, 650f, 160f), _error, _label);
                    return;
                }

                GUI.Label(new Rect(32f, 72f, 650f, 32f), BeatDescription, _label);
                int step = _player.isPlaying ? _player.timeSamples * 16 / _player.clip.samples : -1;
                Row(123f, "Kick", _kick, step, new Color(1f, 0.65f, 0.24f));
                Row(166f, "Snare", _snare, step, new Color(0.61f, 0.78f, 1f));
                Row(209f, "Hi-hat", _hat, step, new Color(0.36f, 0.9f, 0.76f));

                if (GUI.Button(new Rect(32f, 271f, 220f, 48f), "Play Tight"))
                {
                    Play(_tight);
                }
                if (GUI.Button(new Rect(264f, 271f, 220f, 48f), "Play Open"))
                {
                    Play(_open);
                }
                if (GUI.Button(new Rect(496f, 271f, 180f, 48f), "Stop"))
                {
                    _player.Stop();
                }

                string status =
                    !_player.isPlaying ? "Stopped"
                    : _player.clip == _tight ? "Tight plays short hits."
                    : "Open lets the kick and hi-hat ring.";
                GUI.Label(new Rect(32f, 336f, 650f, 36f), status, _label);
            }
            finally
            {
                GUI.matrix = original;
            }
        }
    }
}
