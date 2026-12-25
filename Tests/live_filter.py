"""Run with the local Vox Python. Input and output are raw stereo float32."""
import os, pathlib, shutil, subprocess, sys, tempfile, struct, time
import numpy as np

script = pathlib.Path(__file__).resolve().parents[1] / 'Source' / 'hissy.py'
with tempfile.TemporaryDirectory() as temp:
    # Reuse verified weights offline if the station has already fetched them.
    cache = pathlib.Path(os.environ.get('LOCALAPPDATA', temp)) / 'Nightwave' / 'hissyfilter-514702c059ac.safetensors'
    if cache.is_file():
        shutil.copyfile(cache, pathlib.Path(temp) / cache.name)
    with subprocess.Popen([sys.executable, '-I', '-B', str(script), '1.5'], cwd=temp,
                          stdin=subprocess.PIPE,stdout=subprocess.PIPE) as worker:
        def apply(x):
            worker.stdin.write(struct.pack('<I', len(x)) + x.tobytes())
            worker.stdin.flush()
            data = worker.stdout.read(x.nbytes)
            assert len(data) == x.nbytes, "post-decoder worker must return every stereo frame"
            return np.frombuffer(data, '<f4').reshape(-1,2)
        x=np.random.default_rng(86).normal(0,.03,(384000,2)).astype('<f4')
        y=apply(x)
        assert np.isfinite(y).all() and np.mean(np.abs(y-x)) > .0001
        start=time.monotonic()
        # A 750 ms halo on either side must isolate overlapping decoder windows.
        z=apply(x[96000:288000])
        diff=np.abs(y[132000:252000]-z[36000:-36000])
        print("4s worker seconds",round(time.monotonic()-start,3),"max seam delta",float(diff.max()))
        assert diff.max()<.0001
        # Check the bundled worker actually uses its gain exponent. A 1.0
        # worker or a clamped setting would give the same signal in this test.
        def compare(strength):
            packet = struct.pack('<I',len(x)) + x.tobytes()
            data = subprocess.check_output([sys.executable, '-I', '-B', str(script), str(strength)],
                                           cwd=temp, input=packet, timeout=45)
            return np.frombuffer(data, '<f4').reshape(-1,2)
        for other in (1.0, 2.5):
            assert np.mean(np.abs(compare(other) - y)) > .00001, f"1.5 must differ from {other}"
        assert np.max(np.abs(apply(np.zeros_like(z)))) < 1e-6
        print("PASS 1.5 gain, stereo continuity and silence")
        worker.stdin.close()
        assert worker.wait(15)==0
