"""Check narration processing with a controlled steady noise floor."""
import sys
from pathlib import Path

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "Source"))
from voice import finish


def rms(x):
    return np.sqrt(np.mean(x ** 2))


rate = 48000
rng = np.random.default_rng(24)
tones = np.sin(np.arange(rate * 3) * (2 * np.pi * 450 / rate)) * .04
tones[rate:rate * 2] = 0
raw = (tones + rng.normal(0, .001, tones.size)).astype("float32")
raw[12000] = .8
out = np.frombuffer(finish(raw), dtype="<f4")
assert len(out) == len(raw) and np.isfinite(out).all()
assert .080 < rms(out) < .095 and np.max(np.abs(out)) > 1  # linear float transfer, ahead of AudioMaster
quiet = slice(rate + 3000, rate * 2 - 3000)
spoken = slice(13000, 40000)
assert rms(out[quiet]) / rms(out[spoken]) < .019
assert out[0] == 0 and out[-1] == 0
print("PASS speech level, linear peaks, steady noise attenuation, fade and sample count")
