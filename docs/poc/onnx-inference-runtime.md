## ONNX Runtime
We want to rely on the potentially faster onnx based production inference for the Mars.Server. Training should still rely on TorchSharp

### Considerations
- first evaluate if there could really be a performance gain in production
- is it viable at all?
- we also make this switch to potentially provide the client with an offline engine based on web assembly or native AOT compilation. check compatibility for an onnx based production inference

### Implementation Architecture
- Mars.Server can either use TorchSharp or ONNX Runtime
- provide base library `GammonX.Mars.NN` which offers common interfaces and functionality
    - feature vector extractors
    - custom feature builders
    - models and interfaces
    - net architecture definitions
    - feature extractors
    - everything else which does not rely on TorchSharp or onnx
- create library `GammonX.Mars.NN.TorchSharp` for current torch sharp related functionality
- create library `GammonX.Mars.NN.Onnx` for current onnx related functionality
- `GammonX.Mars.Training` app offers new mode to convert from `.dat` to `.onnx`
- performance baseline for both variants
    - see `GammonX.Server.Performance.NN`