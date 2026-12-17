**AI matching on a graphics card can't be pointed at a model that would end Heiward, and the Snapdragon NPU pack's licenses are named right and kept.**

### What changed

- On a graphics card, AI matching opens only the full-precision model. The DirectML runtime Heiward uses ends the whole program, with no error to catch, if it's given the smaller quantized model the processor uses. Heiward never did that, and now it can't by mistake: any other model is refused and the work runs on the processor.
- The Snapdragon NPU pack comes under two licenses, and the third-party notices now say so: MIT for ONNX Runtime's part, and Qualcomm's own AI Stack License for Qualcomm's NPU libraries. Before, they named only MIT.
- When the NPU pack is downloaded, Heiward now keeps its license files and third-party notices beside it, in `ai\qnn`.

### Before you update

- Nothing: it updates itself as usual. A pack downloaded before this version doesn't get its license files until it's downloaded again; the third-party notices name both licenses either way.
