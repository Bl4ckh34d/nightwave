"""One optional nonverbal cue. No chat text, disk recordings or network access."""
import base64
import contextlib
import io
import json
import os
from pathlib import Path
import sys


def clean(raw, breath):
    import numpy as np
    from scipy import signal
    hz = 24000
    if raw.ndim != 1 or not hz // 6 <= len(raw) <= 3*hz or not np.isfinite(raw).all():
        raise ValueError("Invalid reaction")
    # Ignore isolated clicks before/after the sustained sound. Retain short
    # gaps between the pulses of a laugh and both soft ends of a breath.
    sos = signal.butter(3, [85, 7500], btype="bandpass", fs=hz, output="sos")
    x = signal.sosfiltfilt(sos, raw)
    levels = np.sqrt(np.mean(x[:len(x)//240*240].reshape(-1, 240)**2, axis=1))
    active = levels > max(.0004, np.percentile(levels, 90)*.14)
    sustained = np.flatnonzero(np.convolve(active.astype(int), np.ones(7), "same") >= 5)
    if not len(sustained):
        raise ValueError("Isolated noise")
    a, b = max(0, sustained[0]-3), sustained[-1]+5
    x = x[a*240:b*240].copy()
    if not (.13 if breath else .26) <= len(x)/hz <= (1.1 if breath else 2.2):
        raise ValueError("Unusable cue length")
    if breath:
        # Reject voiced syllables and tonal chirps in place of an exhale.
        frames = x[:len(x)//600*600].reshape(-1, 600)
        power = abs(np.fft.rfft(frames * np.hanning(600)))**2
        ac = np.fft.irfft(power)
        voiced = ac[:, 58:267].max(axis=1) / (ac[:, 0] + 1e-12)
        if np.average(voiced, weights=ac[:, 0]+1e-12) > .31:
            raise ValueError("Voiced breath")
    rms = np.sqrt(np.mean(x*x))
    if rms < .001 or np.max(abs(x)) > 15*rms:
        raise ValueError("Weak or impulsive cue")
    x[:480] *= np.sin(np.linspace(0, np.pi/2, 480))**2
    x[-960:] *= np.cos(np.linspace(0, np.pi/2, 960))**2
    return signal.resample_poly(x, 2, 1).astype("<f4").tobytes()


def render(job, source, model_dir):
    os.environ.update(CUDA_VISIBLE_DEVICES="-1", HF_HUB_OFFLINE="1", TRANSFORMERS_OFFLINE="1",
                      OMP_NUM_THREADS="4", MKL_NUM_THREADS="4", MPLBACKEND="Agg")
    sys.path[:0] = [str(source), str(source/"third_party/Matcha-TTS")]
    import yaml
    import numpy as np
    import soundfile as sf
    import torch
    from hyperpyyaml import load_hyperpyyaml
    from cosyvoice.cli import cosyvoice, frontend
    from cosyvoice.utils.common import set_all_random_seed
    from torchaudio.transforms import Resample
    torch.set_num_threads(4)

    def wav(path, target_rate, min_sr=16000):
        samples, hz = sf.read(io.BytesIO(profile), dtype="float32", always_2d=True)
        mono = torch.from_numpy(samples.mean(1)).unsqueeze(0)
        return Resample(hz, target_rate)(mono) if hz != target_rate else mono

    def configuration(stream, overrides):
        # Load only the inference graph. The training graph requires additional packages.
        config = yaml.compose(stream)
        keep = """__set_seed1 __set_seed2 __set_seed3 __set_seed4 sample_rate llm_input_size
            llm_output_size spk_embed_dim qwen_pretrain_path token_frame_rate token_mel_ratio
            chunk_size num_decoding_left_chunks llm flow hift get_tokenizer feat_extractor allowed_special""".split()
        config.value = [(k, v) for k, v in config.value if k.value in keep]
        return load_hyperpyyaml(yaml.serialize(config), overrides=overrides)

    frontend.load_wav = wav
    cosyvoice.load_hyperpyyaml = configuration
    model = cosyvoice.AutoModel(model_dir=str(model_dir), fp16=False)
    if model.sample_rate != 24000 or torch.cuda.is_available():
        raise ValueError("Unexpected Sophon configuration")
    if job is None:  # Setup probe
        return b""
    profile = base64.b64decode(job["profile"], validate=True)
    tag, speed = {"laugh": ("laughter", 1.), "giggle": ("laughter", 1.13),
                  "breath": ("breath", .96)}[job["cue"]]
    set_all_random_seed(job["seed"])
    audio = model.inference_cross_lingual("You are a helpful assistant.<|endofprompt|>[" + tag + "]",
                                         "profile", stream=False, speed=speed, text_frontend=False)
    samples = torch.cat([p["tts_speech"] for p in audio], dim=-1).squeeze().cpu().numpy()
    return clean(samples, tag == "breath")


if __name__ == "__main__":
    with contextlib.redirect_stdout(sys.stderr):
        request = None if sys.argv[3:] == ["--check"] else json.load(sys.stdin.buffer)
        pcm = render(request, Path(sys.argv[1]), Path(sys.argv[2]))
    sys.stdout.buffer.write(pcm)
