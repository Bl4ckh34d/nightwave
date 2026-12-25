"""Run with the local Vox Python. Input and output are raw stereo float32."""
import pathlib, subprocess, sys, tempfile, struct, time
import numpy as np

script = pathlib.Path(__file__).resolve().parents[1] / 'Source' / 'hissy.py'
with tempfile.TemporaryDirectory() as temp:
    with subprocess.Popen([sys.executable, '-B', str(script)], cwd=temp,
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
        worker.stdin.close()
        assert worker.wait(15)==0
