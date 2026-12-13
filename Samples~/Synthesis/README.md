# Drum synthesis

Compare two drum sounds on the same beat. The scene builds both loops from code. It does not need audio files, a mixer or an input package.

## Listen

1. In **Window > Package Manager**, select **DxAudio**. Open **Samples** and import **Drum synthesis**.
2. Open the imported `Synthesis.unity` scene. Turn down your speakers and press **Play**.
3. Listen to **Tight** for one bar. The white marker follows the current step. A colored tile marks a hit.
4. Select **Play Open**. Listen for the longer kick and hi-hat tails. Both buttons restart the bar at the first kick.
5. Select **Stop** to silence the drums. You can play either loop again.

The scene has its own camera and listener. If you hear nothing, check the Game view's audio mute button and the Console.

## Change the rhythm

Open [DrumGroove.cs](Scripts/DrumGroove.cs). Each row has 16 steps. A `1` plays a hit and a `0` leaves a rest.
In `Kick`, change step 15 (the last `1`) to `0` to remove the extra hit at 1.75 seconds. Save and enter Play Mode again.

The clock runs at 120 beats per minute. Each beat has four steps, so the bar lasts two seconds.
The kick and snare share the second and fourth beats. The sample halves the final mix to leave room for both.

## Change the sound

The two vibe presets choose different ranges for `kickDecay` and `hatDecay`, in seconds.
Both use seed `81`. Change `Seed` to hear another take. Restore it to reproduce the original pair.
The generator checks the first half second of each take. The loop renderer warms up for one bar and keeps
the next 96,000 samples at 48 kHz mono. [SynthesisDemo.cs](Scripts/SynthesisDemo.cs) stores both clips
when the scene starts so the buttons can replay them without rendering again.
