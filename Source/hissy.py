"""ACE Music v1 Flash Hissyfilter, CPU inference at Nightwave's fixed strength.

Nightwave's streaming adapter for the published network by mcnameface.
https://huggingface.co/mcnameface/ACE-Music-v1-Flash-hissyfilter
The calling mixer supplies context on both sides on the decoder's 480-sample grid.
Only the pinned safetensors weights are fetched. No audio is sent.
"""
import hashlib
import os
from pathlib import Path
import struct
import sys
import urllib.request

import torch
import torch.nn.functional as fn
from safetensors.torch import load

REV = '514702c059ac71b1518a768dda3e0cf0bf7fe771'
SHA = '74f58da31229bf72b22a19006f5ce66076ae7c3e74aabccc6726f52b1a1ec1ee'
SIZE = 952200


def weights():
    file = Path('hissyfilter-' + REV[:12] + '.safetensors')
    if file.is_file() and file.stat().st_size == SIZE:
        data = file.read_bytes()
    else:
        url = f'https://huggingface.co/mcnameface/ACE-Music-v1-Flash-hissyfilter/resolve/{REV}/hissyfilter.safetensors'
        with urllib.request.urlopen(url, timeout=30) as reply:
            data = reply.read(SIZE + 1)
        if len(data) != SIZE or hashlib.sha256(data).hexdigest() != SHA:
            raise ValueError('Unexpected Hissyfilter download')
        tmp = file.with_suffix('.' + str(os.getpid()) + '.tmp')
        try:
            with tmp.open('xb') as output:
                output.write(data)
            tmp.replace(file)
        finally:
            tmp.unlink(missing_ok=True)
    if hashlib.sha256(data).hexdigest() != SHA:
        raise ValueError('Invalid Hissyfilter cache')
    return load(data)


torch.set_num_threads(min(6, os.cpu_count() or 1))
params = weights()
window = torch.hann_window(4096)
rates = ((1,1), (2,1), (4,2), (8,1), (16,4), (1,2), (2,1), (4,1), (8,2), (16,1))


def convolve(tensor, name, dilation=1, padding=0):
    return fn.conv2d(tensor, params[name+'.weight'], params[name+'.bias'],
                     padding=padding, dilation=dilation)


@torch.inference_mode()
def filter_stereo(stereo, strength):
    left, right = stereo.unbind(1)
    ms = torch.stack((left+right, left-right)) * .5
    spec = torch.stft(ms, 4096, 480, window=window, return_complex=True)
    level = spec.abs() + 1e-5
    compressed = spec / level.pow(.7)
    features = torch.cat([compressed.real, compressed.imag, level.log()*.2], 0)
    x = convolve(features[None].contiguous(memory_format=torch.channels_last), 'inp', padding=1)
    for i, (t, f) in enumerate(rates):
        key = f'blocks.{i}.'
        norm = key+'norm.norm.'
        y = fn.layer_norm(x.movedim(1,-1), (48,), params[norm+'weight'], params[norm+'bias'])
        y = convolve(y.movedim(-1,1), key+'conv', (f,t), (f,t))
        x = x + convolve(fn.gelu(y), key+'mix')
    re, im = convolve(x, 'out', padding=1)[0].chunk(2)
    # Scale the model's magnitude and phase together, before the inverse STFT.
    gain = 1 + torch.complex(re, im)
    gain = torch.polar((gain.abs() + 1e-8).pow(strength), gain.angle() * strength)
    filtered = spec * gain
    mid, side = torch.istft(filtered, 4096, 480, window=window, length=len(stereo))
    return torch.stack((mid+side, mid-side), 1)


strength = float(sys.argv[1])
while header := sys.stdin.buffer.read(4):
    frames, = struct.unpack('<I', header)
    if not 2048 < frames <= 480000:
        raise ValueError('Invalid stereo block')
    data = bytearray(sys.stdin.buffer.read(frames*8))
    if len(data) != frames*8:
        raise EOFError('Truncated post-decoder audio')
    result = filter_stereo(torch.frombuffer(data, dtype=torch.float32).view(-1, 2), strength)
    sys.stdout.buffer.write(result.numpy().astype('<f4', copy=False).tobytes())
    sys.stdout.buffer.flush()
