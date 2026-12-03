import onnx, sys
for path in [r"C:\Users\Eduu\source\repos\Simtrack.Bridge\Simtrack.Kinect\deps\onnx\detection.onnx",
             r"C:\Users\Eduu\source\repos\Simtrack.Bridge\Simtrack.Kinect\deps\onnx\lm_f.onnx"]:
    m = onnx.load(path)
    print("==", path.split("\\")[-1])
    for i in m.graph.input:
        dims = [d.dim_value if d.dim_value else d.dim_param for d in i.type.tensor_type.shape.dim]
        print("IN ", i.name, dims)
    for o in m.graph.output:
        dims = [d.dim_value if d.dim_value else d.dim_param for d in o.type.tensor_type.shape.dim]
        print("OUT", o.name, dims)