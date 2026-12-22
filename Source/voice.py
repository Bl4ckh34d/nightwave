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
    wav, _, _ = model.generate_with_prompt_cache(
        target_text=job["text"], prompt_cache=cache, inference_timesteps=8, cfg_value=2.0,
        max_len=130, retry_badcase=False)
    data = wav.squeeze().float().cpu().numpy()
    rate = model.sample_rate
    if rate != 48000 or data.ndim != 1 or not (2.0*rate <= len(data) < 18*rate):
        raise ValueError("Unexpected speech format or length")
    peak = np.max(np.abs(data))
    if peak < 0.004 or not np.isfinite(data).all():
        raise ValueError("Invalid voice signal")
    active = np.flatnonzero(np.abs(data) > .022*peak)
    data = data[max(0,active[0]-4200):active[-1]+7500]
    if len(data) < rate * 1.8:
        raise ValueError("Empty announcement")
    # Light compression keeps soft syllables audible above the bed.
    rms = np.sqrt(np.mean(data**2))
    data = .89 * np.tanh(data * (.215 / max(.0001,rms)))
    data[:400] *= np.linspace(0,1,400)
    data[-1500:] *= np.linspace(1,0,1500)
    return data.astype("<f4").tobytes()

if __name__ == "__main__":
    with contextlib.redirect_stdout(sys.stderr):
        pcm = render(json.load(sys.stdin))
    sys.stdout.buffer.write(pcm)
