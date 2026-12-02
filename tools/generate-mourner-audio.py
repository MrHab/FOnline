"""Original deterministic creature foley; no downloaded or third-party samples.

The vocal source is an irregular glottal pulse passed through damped throat
resonances and mixed with turbulent breath. These are synthetic game sounds,
not Runway recordings; replace the WAVs without code changes when approved.
"""
import hashlib
import json
from pathlib import Path
import wave

import numpy as np

ROOT = Path(__file__).resolve().parents[1]
RATE = 44100


def band(signal, center, width):
    frequencies = np.fft.rfftfreq(len(signal), 1 / RATE)
    response = np.exp(-.5 * ((frequencies - center) / width) ** 2)
    return np.fft.irfft(np.fft.rfft(signal) * response, n=len(signal))


def fade(signal, attack=.025, release=.08):
    signal = signal.copy()
    a, r = min(len(signal), int(RATE * attack)), min(len(signal), int(RATE * release))
    signal[:a] *= np.sin(np.linspace(0, np.pi / 2, a)) ** 2
    signal[-r:] *= np.sin(np.linspace(np.pi / 2, 0, r)) ** 2
    return signal


def voice(seconds, start, end, seed, sob=False):
    rng = np.random.default_rng(seed)
    t = np.arange(int(RATE * seconds)) / RATE
    progress = t / seconds
    # Breath pressure and pitch are deliberately irregular, without tonal drones.
    pitch = start + (end - start) * progress + 4 * np.sin(2 * np.pi * 8.3 * t)
    pitch += 10 * np.sin(2 * np.pi * 2.1 * t) * (1 - progress)
    phase = np.cumsum(pitch) / RATE
    glottis = sum(np.sin(2 * np.pi * phase * h + .17 * np.sin(2 * np.pi * 17 * t)) / h ** 1.25
                  for h in range(1, 25))
    glottis *= .7 + .3 * np.sin(2 * np.pi * 31.7 * t)
    voiced = .8 * band(glottis, 340, 170) + 1.2 * band(glottis, 820, 230) + .4 * band(glottis, 1540, 320)
    air = band(rng.normal(size=len(t)), 950, 700)
    texture = band(rng.normal(size=len(t)), 2600, 1100)
    envelope = np.sin(np.pi * progress) ** .55
    if sob:
        # Two chest contractions followed by a falling hollow exhalation.
        envelope *= .22 + .78 * (np.exp(-((progress - .25) / .13) ** 2)
                                 + .8 * np.exp(-((progress - .64) / .21) ** 2))
    return fade((voiced + .16 * air + .035 * texture) * envelope)


def build():
    rng = np.random.default_rng(17105)
    step_n = int(RATE * .23)
    t = np.arange(step_n) / RATE
    step = (band(rng.normal(size=step_n), 1200, 1100) * np.exp(-t * 32)
            + .7 * np.sin(2 * np.pi * (140 - 90 * t / .23) * t) * np.exp(-t * 45))
    sounds = {
        'idle': voice(1.5, 90, 66, 1) * .7,
        'step': fade(step, .006, .045),
        'lure': voice(1.05, 235, 112, 2, sob=True),
        'attack': voice(.36, 160, 72, 3),
        'hurt': voice(.32, 295, 145, 4),
        'death': voice(1.6, 165, 48, 5, sob=True),
    }
    output = ROOT / 'unity-client/Assets/Resources/Audio/Creatures/Mourner'
    output.mkdir(parents=True, exist_ok=True)
    rows = []
    audition = []
    for cue, signal in sounds.items():
        signal = .72 * signal / max(.00001, np.max(np.abs(signal)))
        pcm = np.round(signal * 32767).astype('<i2')
        file = output / (cue + '.wav')
        with wave.open(str(file), 'wb') as stream:
            stream.setparams((1, 2, RATE, len(pcm), 'NONE', 'not compressed'))
            stream.writeframes(pcm.tobytes())
        rows.append({'cue': cue, 'file': str(file.relative_to(ROOT)).replace('\\', '/'),
                     'seconds': len(pcm) / RATE, 'sha256': hashlib.sha256(file.read_bytes()).hexdigest(),
                     'peak': float(np.max(np.abs(signal))), 'rms': float(np.sqrt(np.mean(signal ** 2)))})
        audition.extend([pcm, np.zeros(int(RATE * .65), dtype='<i2')])
    art = ROOT / 'art/audio/mourner-waterworks'
    art.mkdir(parents=True, exist_ok=True)
    with wave.open(str(art / 'audition.wav'), 'wb') as stream:
        stream.setparams((1, 2, RATE, 0, 'NONE', 'not compressed'))
        stream.writeframes(np.concatenate(audition).tobytes())
    (art / 'manifest.json').write_text(json.dumps({
        'source': 'project-authored deterministic DSP; no external samples or Runway generation',
        'status': 'integrated synthetic first pass; owner listening acceptance pending',
        'generator': 'tools/generate-mourner-audio.py', 'sampleRate': RATE, 'channels': 1, 'bits': 16,
        'auditionOrder': list(sounds), 'clips': rows,
    }, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    print(json.dumps(rows))


if __name__ == '__main__':
    build()
