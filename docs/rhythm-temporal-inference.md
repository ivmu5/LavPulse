# Temporal beat inference / Нативный инференс музыкальных долей

The portable checks can run the FP32 TCN with locally exported weights and normalized audit features.

    dotnet run --project tests/Laveyana.Audio.Playback.Checks -c Release -- --rhythm-sequence-infer /work/tcn.json /work/features /work/activations

The feature directory contains little-endian float32 files ending in f32, eight normalized values per row on the 100 Hz clock. Use the five locally normalized audit-flux bands followed by three normalized positive envelope differences. The output has two values per row in the same order as the trained beat and conditional downbeat heads. Use a fresh output directory. The replay prints elapsed milliseconds and managed allocations for inference, excluding file I/O.

The runner uses portable `Vector<float>` for the pointwise layers and two reusable scratch arrays per invocation. It retains 126 frames of context on both sides of each chunk. The six dilations are 1, 2, 4, 8, 16 and 32 with five taps each. This gives a 253-frame receptive field and exact agreement between full-block and chunked execution within the same build.

Нативный эксперимент принимает локально обученные веса версии 1. Проверки сравнивают целый и нарезанный проход, границы рецептивного поля, порядок каналов и отмену. Офлайн-вычисления запускаются только явной командой.
