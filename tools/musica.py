"""Compõe a trilha original da tela Sobre: python tools/musica.py  (precisa de numpy, scipy e ffmpeg).

Peça própria em dó menor, orquestral e eletrônica: pulso grave, arpejo de sintetizador, cordas, metais e tambores.
Nenhuma melodia existente é citada. Começa e termina em silêncio para repetir sem emenda audível."""
import subprocess, sys
from functools import lru_cache
from pathlib import Path
import numpy as np
from scipy.signal import butter, fftconvolve, sosfilt

SR, BPM, BARS = 44100, 100, 32
BEAT = 60 / BPM; BAR = 4 * BEAT; N = int((BARS * BAR + 3.5) * SR)
rng = np.random.default_rng(82)
dry, wet = np.zeros((2, N)), np.zeros((2, N))
hz = lambda m: 440 * 2 ** ((m - 69) / 12)

def put(x, t, gain, pan=0., send=.3):
    i = int(t * SR); x = x[:max(0, N - i)]; g = np.array([[np.cos((pan + 1) * np.pi / 4)], [np.sin((pan + 1) * np.pi / 4)]])
    dry[:, i:i + len(x)] += g * x * gain; wet[:, i:i + len(x)] += g * x * gain * send

def saw(m, dur, cut, det=(0,), vib=0.):
    """Dente de serra aditiva; o corte varia no tempo harmônico a harmônico, como um filtro real."""
    t = np.arange(int(dur * SR)) / SR; c = np.broadcast_to(cut(t) if callable(cut) else cut, t.shape); out = np.zeros_like(t); top = c.max() * 3
    for d in det:
        f = hz(m + d); ph = 2 * np.pi * f * t + rng.uniform(0, 6.28) + vib * np.sin(2 * np.pi * 5.1 * t) * np.minimum(1, t)
        for h in range(1, int(min(top, 15000) / f) + 1): out += np.sin(h * ph) / h / (1 + (h * f / c) ** 4)
    return out / len(det)

def env(n, a, r):
    e = np.ones(n); a = min(int(a * SR), n // 2); r = min(int(r * SR), n - a); e[:a] = np.sin(np.linspace(0, np.pi / 2, a)) ** 2; e[n - r:] *= np.cos(np.linspace(0, np.pi / 2, r)) ** 2; return e

@lru_cache(None)
def arp(m, cut): x = saw(m, .30, lambda t: 180 + cut * np.exp(-t * 13), (-.05, .06)); return x * np.exp(-np.arange(len(x)) / SR * 9) * env(len(x), .003, .06)
def strings(m, dur, cut=1500): x = saw(m, dur + .9, cut, (-.11, -.05, .01, .07, .12), .10); return x * env(len(x), .7, .9)
def brass(m, dur, cut=2100): x = saw(m, dur + .35, lambda t: 220 + cut * (1 - np.exp(-t * 5)) * np.exp(-t * .35), (-.07, 0, .06), .06); return np.tanh(1.5 * x) * env(len(x), .06, .35)
def bass(m, dur): x = saw(m, dur, lambda t: 120 + 520 * np.exp(-t * 9), (-.04, .04)) + .8 * np.sin(2 * np.pi * hz(m) * np.arange(int(dur * SR)) / SR); return x * env(len(x), .004, .05)
@lru_cache(None)
def taiko(f): t = np.arange(int(1.3 * SR)) / SR; return np.sin(2 * np.pi * (f * t + f * .09 * (1 - np.exp(-t * 22)))) * np.exp(-t * 4.6) + .25 * sosfilt(butter(2, [150, 1400], 'band', fs=SR, output='sos'), rng.normal(size=len(t))) * np.exp(-t * 34)
@lru_cache(None)
def hat(): t = np.arange(int(.07 * SR)) / SR; return sosfilt(butter(2, 7000, 'high', fs=SR, output='sos'), rng.normal(size=len(t))) * np.exp(-t * 75)
def bell(m): t = np.arange(int(2.4 * SR)) / SR; return sum(a * np.sin(2 * np.pi * hz(m) * k * t) * np.exp(-t * d) for k, a, d in ((1, 1, 1.8), (2.01, .4, 3), (3.98, .16, 6))) * env(len(t), .002, .4)
def swell(dur): t = np.arange(int(dur * SR)) / SR; return sosfilt(butter(2, [500, 5200], 'band', fs=SR, output='sos'), rng.normal(size=len(t))) * (t / dur) ** 3 * env(len(t), .01, .04)

# Dois compassos por acorde: baixo, acorde das cordas, notas do arpejo
CM, AB, FM, G, EB, BB = (36, (48, 55, 63, 67), (60, 63, 67, 74)), (32, (48, 56, 60, 63), (60, 63, 68, 70)), (29, (48, 53, 56, 65), (60, 65, 68, 72)), (31, (50, 55, 59, 67), (59, 62, 67, 74)), (27, (51, 55, 58, 67), (58, 63, 67, 70)), (34, (50, 53, 58, 65), (58, 62, 65, 72))
PROG = [CM, CM, CM, AB, FM, G, CM, EB, AB, BB, FM, AB, CM, AB, FM, CM]
# Motivo próprio: sobe por graus conjuntos, salta para a sexta e recua. (tempo, nota, duração em tempos)
TEMA = [(0, 60, 3), (3, 62, 1), (4, 63, 2), (6, 68, 2), (8, 67, 5), (13, 65, 1), (14, 63, 2), (16, 60, 3), (19, 63, 1), (20, 65, 4), (24, 62, 6)]

def compor():
    for k in range(4): put(saw(24, BAR * 9, lambda t: 90 + 70 * np.sin(t * .4) ** 2, (-.06, .05)) * env(int(BAR * 9 * SR), 2.5, 2.5), k * BAR * 8 if k < 3 else BAR * 23, .10 if k < 3 else .12)
    for i, (b, ac, ar) in enumerate(PROG):
        t0 = 2 * i * BAR; forte = 6 <= i <= 9 or 12 <= i <= 14; pausa = i in (10, 11)
        if i >= 1 and i < 15:
            for j, m in enumerate(ac): put(strings(m + (12 if pausa and j > 1 else 0), 2 * BAR, 1900 if forte else 1000 if not pausa else 1300), t0, .075 if forte else .062, (j - 1.5) * .4, .6)
        if i < 15 and not pausa:
            for s in range(32):
                m = ar[(s * 3 + s // 8) % 4] + (12 if s % 8 == 6 else 0); cut = 700 + 2600 * min(1, i / 7) * (.65 + .35 * np.sin((i * 32 + s) / 41)); put(arp(m, round(cut / 200) * 200), t0 + s * BEAT / 4, .16 * (1 if s % 4 == 0 else .72) * (min(1, .35 + s / 40) if i == 0 else 1), .55 * np.sin(s * .8), .45)
        if i < 15 and not pausa:
            for s in range(16): put(bass(b if s % 8 != 7 else b + 12, BEAT / 2 * .9), t0 + s * BEAT / 2, (.10 if i < 3 else .19) * (1 if s % 4 == 0 else .75), 0, .06)
        if pausa:
            for s, m in enumerate(ar + ar[::-1]): put(bell(m + 12), t0 + s * BEAT, .10, .5 * (-1) ** s, .9)
        if i >= 3 and i < 15 and not pausa:
            for bt, g in ((0, 1), (1.5, .55), (2, .8), (3.5, .5), (4, 1), (5.5, .55), (6, .8), (6.75, .5), (7, .6), (7.5, .75)):
                if forte or bt in (0, 4): put(taiko(52 if bt % 4 == 0 else 70), t0 + bt * BEAT, .42 * g * (1 if forte else .55), 0 if bt % 4 == 0 else .3, .35)
        if forte:
            for s in range(32): put(hat(), t0 + s * BEAT / 4, .045 if s % 4 == 2 else .02, .3, .1)
    for ini, oit, g in ((12, 0, .20), (24, 0, .20), (24, 12, .10)):
        for b, m, d in TEMA:
            if ini * 4 + b < 120: put(brass(m + oit, d * BEAT), ini * BAR + b * BEAT, g, -.15 if not oit else .25, .5); put(brass(m - 12, d * BEAT, 1300), ini * BAR + b * BEAT, g * .55, .15, .4)
    for b in (12, 24): put(swell(BAR), (b - 1) * BAR, .11, 0, .5); put(taiko(40), b * BAR, .6, 0, .7)
    for j, m in enumerate((36, 48, 55, 60, 67)): put(strings(m, 1.4 * BAR, 900), 30 * BAR, .09, (j - 2) * .3, .8)
    put(taiko(40), 30 * BAR, .5, 0, .8); put(bell(84), 30 * BAR, .07, 0, 1)

compor()
t = np.arange(int(2.9 * SR)) / SR; ir = np.stack([sosfilt(butter(1, [180, 5200], 'band', fs=SR, output='sos'), rng.normal(size=len(t))) * np.exp(-t * 2.3) for _ in range(2)]); ir /= np.sqrt((ir ** 2).sum(1, keepdims=True))
mix = dry + .55 * np.stack([fftconvolve(wet[c], ir[c])[:N] for c in (0, 1)]); mix = sosfilt(butter(2, 28, 'high', fs=SR, output='sos'), mix); mix /= np.abs(mix).max(); mix = np.tanh(1.7 * mix) / np.tanh(1.7)
f = int(.5 * SR); mix[:, :f] *= np.linspace(0, 1, f); f = int(3 * SR); mix[:, -f:] *= np.linspace(1, 0, f) ** 1.5
saida = Path(sys.argv[1]) if len(sys.argv) > 1 else Path(__file__).parent.parent / 'src' / 'sobre.mp3'
subprocess.run(['ffmpeg', '-y', '-loglevel', 'error', '-f', 'f32le', '-ar', str(SR), '-ac', '2', '-i', '-', '-af', 'loudnorm=I=-18:TP=-1.5:LRA=11', '-ar', str(SR), '-b:a', '128k', '-map_metadata', '-1', '-metadata', 'title=NetGrid', '-metadata', 'artist=Fernando J. Cordeiro', str(saida)], input=mix.T.astype('<f4').tobytes(), check=True)
print(saida, round(N / SR, 1), 's')
