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
    # guard is an incomplete take and must never be aired.
    max_seconds = job.get("max_seconds", 60)
    frame_samples = model.patch_size * model._decode_chunk_size
    rate = model.sample_rate
    if rate != 48000:
        raise ValueError("Unexpected voice sample rate")

    def take(text, remaining):
        budget = int(remaining // frame_samples)
        if budget < 1:
            raise ValueError("No time left for speech")
        wav, _, features = model.generate_with_prompt_cache(
            target_text=text, prompt_cache=cache, inference_timesteps=8, cfg_value=2.0,
            max_len=budget, retry_badcase=False)
        if features.shape[0] >= budget:
            raise ValueError("Incomplete speech")
        data = wav.squeeze().float().cpu().numpy()
        if data.ndim != 1 or len(data) < rate // 4 or not np.isfinite(data).all():
            raise ValueError("Unexpected speech format or length")
        peak = np.max(np.abs(data))
        if peak < .004:
            raise ValueError("Invalid voice signal")
        active = np.flatnonzero(np.abs(data) > .022*peak)
        return data[max(0,active[0]-4200):active[-1]+7500].copy()

    # All turns share one Vox model and reference embedding. Trim only
    # surplus silence at interior joins. Keep natural stress within each
    # phrase and master the entire break once, never normalize each word.
    parts = job.get("parts") or [job["text"]]
    remaining = max_seconds*rate
    takes = []
    try:
        for part in parts:
            audio = take(part, remaining)
            remaining -= len(audio)
            takes.append(audio)
        data = join_takes(takes)
    except ValueError:
        if len(parts) == 1:
            raise
        # A failed clause cannot leave a half-spoken transition on air.
        data = take(job["text"], max_seconds*rate)
    minimum = rate // 3 if max_seconds == 3 else rate
    if not minimum <= len(data) <= max_seconds*rate:
        raise ValueError("Empty or incomplete announcement")
    return finish(data)

def join_takes(takes):
    import numpy as np
    if len(takes) == 1:
        return takes[0]
    levels = np.array([np.sqrt(np.mean(t*t)) for t in takes])
    target = np.median(levels)
    out = []
    for i, (samples, level) in enumerate(zip(takes, levels)):
        if len(samples) < 4800 or level < 1e-5:
            raise ValueError("Incomplete speech clause")
        # Only correct large level differences, at most 3 dB either way.
        ratio = target / level
        samples = samples * np.clip(ratio, .71, 1.41) if ratio < .79 or ratio > 1.26 else samples.copy()
        if i:
            samples[:240] *= np.sin(np.linspace(0, np.pi/2, 240))**2
        if i+1 < len(takes):
            samples[-480:] *= np.cos(np.linspace(0, np.pi/2, 480))**2
        out.append(samples)
    return np.concatenate(out)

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
    # Return linear, unclipped float PCM. The shared offline mastering stage
    # in Nightwave handles sibilance and peaks before playback and export.
    data = data * (.088 / max(.0001, rms))
    data[:400] *= np.linspace(0, 1, 400)
    data[-1500:] *= np.linspace(1, 0, 1500)
    return data.astype("<f4").tobytes()

if __name__ == "__main__":
    with contextlib.redirect_stdout(sys.stderr):
        pcm = render(json.load(sys.stdin))
    sys.stdout.buffer.write(pcm)
