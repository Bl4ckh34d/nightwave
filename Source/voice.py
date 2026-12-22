"""Local VoxCPM2 adapter. The voice profile and announcement travel in memory."""
import base64
import contextlib
import io
import json
import sys

def render(job):
    import numpy as np
    import torch
    from voxcpm import VoxCPM
    torch.set_num_threads(9)
    prior = torch.get_default_dtype()
    torch.set_default_dtype(torch.bfloat16)
    try:
        model = VoxCPM.from_pretrained(job["path"], device="cpu", optimize=False,
                                      local_files_only=True, load_denoiser=False).tts_model
    finally:
        torch.set_default_dtype(prior)
    torch.manual_seed(job["seed"])
    profile = io.BytesIO(base64.b64decode(job["profile"]))
    cache = model.build_prompt_cache(reference_wav_path=profile)
    # Let Vox finish the utterance naturally. A hit on the decoder's stop
    # guard is an incomplete take and must never be aired or archived.
    max_seconds = job.get("max_seconds", 60)
    frame_samples = model.patch_size * model._decode_chunk_size
    budget = int(max_seconds * model.sample_rate / frame_samples)
    wav, _, features = model.generate_with_prompt_cache(
        target_text=job["text"], prompt_cache=cache, inference_timesteps=8, cfg_value=2.0,
        max_len=budget, retry_badcase=False)
    if features.shape[0] >= budget:
        raise ValueError("Incomplete speech")
    data = wav.squeeze().float().cpu().numpy()
    rate = model.sample_rate
    if rate != 48000 or data.ndim != 1 or not (rate <= len(data) <= max_seconds*rate):
        raise ValueError("Unexpected speech format or length")
    peak = np.max(np.abs(data))
    if peak < 0.004 or not np.isfinite(data).all():
        raise ValueError("Invalid voice signal")
    active = np.flatnonzero(np.abs(data) > .022*peak)
    data = data[max(0,active[0]-4200):active[-1]+7500]
    if len(data) < rate:
        raise ValueError("Empty announcement")
    return finish(data)

def finish(data):
    """Reduce steady room noise from quiet frames while preserving consonants."""
    import numpy as np
    size, hop = 1536, 384
    window = np.hanning(size)
    padded = np.pad(data, (size, size))
    frames = np.lib.stride_tricks.sliding_window_view(padded, size)[::hop]
    spectra = np.fft.rfft(frames * window)
    power = abs(spectra)**2
    levels = power.sum(axis=1)
    # Estimate noise only from genuinely quiet frames inside the recording.
    inner = levels[4:-4]
    quiet = np.flatnonzero(inner <= min(np.percentile(inner, 10), .01 * inner.mean())) + 4
    if quiet.size >= 6:
        floor = power[quiet].mean(axis=0)
        # Smooth gains across neighbouring bins and frames to avoid musical noise.
        def smooth(x, radius, axis):
            pad = [(0, 0), (0, 0)]
            pad[axis] = (radius + 1, radius)
            sums = np.cumsum(np.pad(x, pad, mode="edge"), axis=axis)
            width = radius * 2 + 1
            if axis == 1:
                return (sums[:, width:] - sums[:, :-width]) / width
            return (sums[width:] - sums[:-width]) / width
        local = smooth(smooth(power, 4, 1), 2, 0)
        noise = smooth(floor[None, :], 4, 1)
        spectra *= np.clip(1 - 1.1 * noise / (local + 1e-14), .30, 1)
        result = np.zeros_like(padded)
        for i, segment in enumerate(np.fft.irfft(spectra)):
            result[i*hop:i*hop+size] += segment * window
        data = result[size:-size] / 1.5
    rms = np.sqrt(np.mean(data**2))
    data = data * (.092 / max(.0001, rms))
    # Linear on ordinary syllables, gentle limit only on large peaks.
    peaks = np.abs(data) > .54
    data[peaks] = np.sign(data[peaks]) * (.54 + .22 * np.tanh((np.abs(data[peaks]) - .54) / .22))
    data[:400] *= np.linspace(0, 1, 400)
    data[-1500:] *= np.linspace(1, 0, 1500)
    return data.astype("<f4").tobytes()

if __name__ == "__main__":
    with contextlib.redirect_stdout(sys.stderr):
        pcm = render(json.load(sys.stdin))
    sys.stdout.buffer.write(pcm)
