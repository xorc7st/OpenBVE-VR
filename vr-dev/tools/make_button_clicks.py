"""Makes the VR cab buttons' click sounds (assets/VrKit/Common/ButtonPress.wav, ButtonRelease.wav): a push button's
snap as it goes over centre, and its lighter spring back. Synthesised (no recordings to licence): a few milliseconds of
filtered noise and two short resonances, like a small plastic cap on a metal switch body."""
import numpy as np, wave, os

RATE = 44100

def click(length, parts, seed):
    rng = np.random.default_rng(seed)
    n = int(RATE * length)
    t = np.arange(n) / RATE
    out = np.zeros(n)
    for start, freq, decay, amp, noise in parts:
        s = int(start * RATE)
        tt = t[: n - s]
        env = np.exp(-tt / decay)
        tone = np.sin(2 * np.pi * freq * tt) * (1 - noise) + rng.standard_normal(len(tt)) * noise
        out[s:] += amp * env * tone
    # a gentle high-pass, so nothing thumps
    out = np.append(out[0], out[1:] - 0.92 * out[:-1])
    out /= np.max(np.abs(out)) + 1e-9
    fade = np.minimum(1.0, (n - np.arange(n)) / (0.004 * RATE))
    return (out * fade * 0.8 * 32767).astype(np.int16)

def write(path, data):
    with wave.open(path, 'wb') as w:
        w.setnchannels(1); w.setsampwidth(2); w.setframerate(RATE)
        w.writeframes(data.tobytes())
    print('wrote', path, len(data) / RATE, 's')

here = os.path.dirname(os.path.abspath(__file__))
common = os.path.join(here, '..', '..', 'assets', 'VrKit', 'Common')
# press: the snap (bright, noisy), then the cap bottoming on the body (lower)
write(os.path.join(common, 'ButtonPress.wav'), click(0.06, [
    (0.000, 3800, 0.0016, 1.0, 0.7),
    (0.000, 1900, 0.0030, 0.6, 0.3),
    (0.009, 1150, 0.0045, 0.55, 0.2),
    (0.009, 4200, 0.0012, 0.35, 0.8)], 1))
# release: the spring back, lighter and higher
write(os.path.join(common, 'ButtonRelease.wav'), click(0.045, [
    (0.000, 4600, 0.0012, 0.8, 0.7),
    (0.000, 2300, 0.0022, 0.45, 0.3),
    (0.006, 1600, 0.0030, 0.3, 0.2)], 2))
