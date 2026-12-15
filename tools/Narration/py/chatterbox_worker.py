"""Chatterbox, kept loaded for tools/Narration/src/provider-chatterbox.js.

One JSON request per line on stdin:
  {"text": "...", "ref": "/abs/ref.wav", "exaggeration": 0.5, "cfgWeight": 0.5, "temperature": 0.8, "seed": 1,
   "out": "/abs/out.f32"}
It writes the samples as raw little-endian float32 to "out" and answers one JSON line on stdout:
  {"ok": true, "rate": 24000} or {"ok": false, "error": "..."}
The first line it prints is {"ready": true} once the model has loaded. Everything else (library logs) goes to stderr,
so stdout carries only these answers.
"""
import json
import os
import sys

answers = os.fdopen(os.dup(sys.stdout.fileno()), "w", buffering=1)
sys.stdout = sys.stderr  # library prints must not mix with the answers


def answer(obj):
    answers.write(json.dumps(obj) + "\n")
    answers.flush()


def main():
    import numpy as np
    import torch
    from chatterbox.tts import ChatterboxTTS

    torch.set_num_threads(max(1, os.cpu_count() or 1))
    model = ChatterboxTTS.from_pretrained(device="cpu")
    answer({"ready": True})

    for line in sys.stdin:
        line = line.strip()
        if not line:
            continue
        try:
            req = json.loads(line)
            # The same seed gives the same take, so regenerating an unchanged line sounds the same.
            torch.manual_seed(int(req.get("seed", 1)))
            with torch.inference_mode():
                wav = model.generate(
                    req["text"],
                    audio_prompt_path=req["ref"],
                    exaggeration=float(req.get("exaggeration", 0.5)),
                    cfg_weight=float(req.get("cfgWeight", 0.5)),
                    temperature=float(req.get("temperature", 0.8)),
                )
            samples = wav.squeeze().detach().cpu().numpy().astype("<f4")
            with open(req["out"], "wb") as f:
                f.write(samples.tobytes())
            answer({"ok": True, "rate": int(model.sr)})
        except Exception as e:  # report and keep serving
            answer({"ok": False, "error": f"{type(e).__name__}: {e}"})


if __name__ == "__main__":
    try:
        main()
    except Exception as e:
        answer({"ok": False, "fatal": True, "error": f"{type(e).__name__}: {e}"})
        sys.exit(1)
