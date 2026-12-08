# Float DSP state on Unity's Mono

Issue [#300](https://github.com/Ambiguous-Interactive/DxAudio/issues/300) asks which float paths Unity's Mono runs
slower than double, and why. The probe [dsp-float-state-probe.cs.txt](./dsp-float-state-probe.cs.txt) times six
shapes. Each shape has a float twin and a double twin that read the same float coefficients:

- a one-pole low pass with its state in locals, in an array, or in fields;
- a stream with no state, a cubic soft clip;
- the 40 Hz, Q 20 state-variable low pass, with its integrators in an array (as `DspFilter` keeps them) or in locals.

Each shape runs 8 stereo voices of 1,024 frames: 64 warm-up passes, then 3 rounds of 240 paired passes, as in the #185
probe. Each twin also renders 16 blocks from reset, and the probe hashes block 16. Then the probe times each
`DspRenderWorkload.Cases` row and the production `DspFilter`. In a Windows editor, it then calls the exported
`mono_jit_parse_options` with `-O=-float32`. It runs the shapes again on new generic instances, then does the same with
`-O=float32`. Both calls start from the runtime's default set, so they differ only in `float32`.

Dispatch run 47990174778 ran it in the Unity 6000.5.2f1 editor and in a Windows x64 IL2CPP development player, both on
an i9-13900KF. The editor ran it in two projects at the same time. The player ran alone. The raw lines are in
[dsp-float-state-data.md](./dsp-float-state-data.md).

Unity's Mono fork keeps `MONO_OPT_FLOAT32` in its default set (`DEFAULT_OPTIMIZATIONS` in `mono/mini/driver.c`,
branch `unity-main` of `Unity-Technologies/mono`). With that option off, the amd64 back end adds `cvtss2sd` to each
float load and `cvtsd2ss` to each float store (`OP_LOADR4_MEMBASE` and `OP_STORER4_MEMBASE_REG` in
`mono/mini/mini-amd64.c`).

Each cell is the float twin's p50 over the double twin's p50. A cell gives the range over 3 rounds, and in the editor
over both projects. Above 1, double is faster. The editor's `-O=-float32` ranges are within 0.10 of its as-run ranges,
and its hashes are the same, so the table leaves them out. The editor's rounds ran at two speed levels, and the ratio
was lower at the slow level: for example 1.37 against 1.68 for the one-pole with its state in locals. The i9-13900KF
has performance and efficiency cores, and the editors shared the CPU. Either can cause the two levels.

| Shape            | 6000.5 editor, as run | 6000.5 editor, `-O=float32` | IL2CPP player |
| ---------------- | --------------------- | --------------------------- | ------------- |
| one-pole, locals | 1.37-1.68             | 0.93-0.95                   | 0.96-0.97     |
| one-pole, array  | 1.58-1.90             | 0.95-0.97                   | 0.99-1.00     |
| one-pole, fields | 1.37-1.68             | 0.99-1.00                   | 0.98          |
| stream, no state | 4.86-5.51             | 0.77-0.78                   | 0.73-0.74     |
| filter, array    | 2.34-2.82             | 0.98-1.00                   | 0.97-0.98     |
| filter, locals   | 1.82-2.14             | 1.14-1.16                   | 1.00-1.02     |

- The editor runs with `float32` off. As run, it renders the same block-16 hashes as under `-O=-float32`. Under
  `-O=float32`, its float twins render the IL2CPP player's hashes. So the editor's own process shows the cause. The
  [#185 probe](./dsp-precision.md#unity-cpu-and-allocation) only inferred it from a Mono 6.8 proxy.
- With `float32` off, every shape is slower in float, not only the shapes with state in fields or arrays. State in
  locals is as slow as state in fields. The stream, which keeps no state, is the slowest. Moving the filter's state
  from an array into locals removes part of the cost, but that filter still takes 1.82 to 2.14 times the double time.
- With `float32` on in the same editor, float takes 0.77 to 1.16 times the double time. The filter with its state in an
  array, as `DspFilter` keeps it, takes 0.98 to 1.00 times. So the option explains most of the float-double gap that
  the #185 probe left open. Only the filter with its state in locals stays slower in float, at 1.14 to 1.16 times. The
  option does not explain the editor's gap to the player: with the option on, the editor ran the filter shapes at 46.8
  to 96.1 us, against 24.4 to 35.7 us in the player.
- The Mono 6.8 proxy on ARM64 shows the same direction, but smaller. With the option off, the state shapes take 1.26
  to 1.51 times the double time, and the stream 1.09 to 1.11 times.
- In the IL2CPP player, double state costs 0.9% to 3.2% for the one-pole shapes. It costs -2.0% to +2.8% for the filter
  shapes (median paired difference). The double stream, which converts each float sample to double and back, costs 34.6%
  to 36.5%. For the one-pole, where the state is held matters more: its float twin took 34.4 us with the state in
  fields, 21.1 to 21.2 us in an array and 12.6 to 12.7 us in locals. The filter showed no steady gain from locals.
- The double twins render the same block-16 hash on every runtime here: the editor under both settings, the IL2CPP
  player, and CoreCLR 10 and Mono 6.8 on ARM64. These twins use only addition, subtraction and multiplication, with
  fixed coefficients.
- The float twins of the five shapes with state render two signals. One comes where `float32` is on: IL2CPP, CoreCLR,
  Mono 6.8 by default, and the editor under `-O=float32`. The other comes where it is off. The stream's inputs and
  products are exact, so its twins match everywhere.
- For the filter with fixed coefficients, the editor's float output is within 8.6e-8 of the shared double output after
  16 blocks, and the player's within 5.8e-8. So the two are at most 1.44e-7 apart, about 0.15 times 2^-20. On the Mono
  6.8 proxy, the #185 probe's production filter changes by up to 2.5e-5 between the two settings. That filter also ramps
  its corner and computes its coefficients each frame in float. So most of that gap likely comes from the ramp and the
  coefficients, not from the integrators.

The production workloads give the scale of the editor's cost, but not its cause: they did not run under the toggle.
Cells are p50 in us at 8 stereo voices, on the same CPU. Each cell is one run of 240 passes, and editor runs vary. In
the same job, `DspHostTests` measured Tremolo at 31.5 and 48.0 us, and Phaser at 183.5 and 280.9 us.

| Workload           | 6000.5 editor | IL2CPP player | Editor / IL2CPP |
| ------------------ | ------------- | ------------- | --------------- |
| Filter             | 418.4-419.0   | 83.2          | 5.0             |
| Distortion         | 133.9-134.3   | 26.6          | 5.0             |
| Phaser             | 186.7-191.8   | 26.7          | 7.0-7.2         |
| Phaser, bursts     | 192.9-280.9   | 27.2          | 7.1-10.3        |
| Delay              | 77.1-114.7    | 11.8          | 6.5-9.7         |
| Reverb             | 147.1-212.6   | 19.1          | 7.7-11.1        |
| Reverb, bursts     | 212.4-212.6   | 19.1          | 11.1            |
| Tremolo            | 48.0          | 11.5          | 4.2             |
| Noise Gate         | 62.9-63.1     | 19.2          | 3.3             |
| Noise Gate, bursts | 98.6-160.6    | 20.5          | 4.8-7.8         |
| Chorus             | 197.0-271.7   | 70.7          | 2.8-3.8         |
| Stereo Width       | 24.7          | 8.1           | 3.0             |

At 8 voices, every workload ran 2.8 to 11.1 times slower in the editor than in the player. Every
`DspRenderWorkload.Cases` row stayed within its `DspHostTests` budget in the editor. The Filter row is the production
`DspFilter`, which has no budget there.

The decision that follows from these numbers is in [DSP numeric precision](./dsp-precision.md#decision).
