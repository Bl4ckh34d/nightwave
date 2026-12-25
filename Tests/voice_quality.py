"""Exercise the actual worker without loading a speech model or opening a stream."""
import importlib.util
from pathlib import Path
import numpy as np

source = Path(__file__).resolve().parents[1] / "Source"
spec = importlib.util.spec_from_file_location("nightwave_voice", source / "voice.py")
voice = importlib.util.module_from_spec(spec)
spec.loader.exec_module(voice)
hz = 48000
tone = np.sin(2*np.pi*175*np.arange(hz)/hz).astype(np.float32)*.12
noisy = tone.copy()
noise = np.random.default_rng(43).normal(0, .025, size=9600)
noisy[:9600] = noise
assert voice.bad_opening(noisy) and not voice.bad_opening(tone)
noisy[2880:9600] = tone[2880:9600]
assert not voice.bad_opening(noisy), "ordinary initial consonants must not cause a retry"
finished = np.frombuffer(voice.finish(tone), "<f4")
assert finished.shape == tone.shape and np.isfinite(finished).all()
assert abs(finished[0]) < .001 and abs(finished[-1]) < .001
print("PASS speech onset, consonants, continuous take length and fades")
