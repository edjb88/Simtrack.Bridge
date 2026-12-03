using System;
using Microsoft.ML.OnnxRuntime;

internal static class Inspect
{
    private static void Main(string[] args)
    {
        using (var session = new InferenceSession(args[0]))
        {
            Console.WriteLine("== " + System.IO.Path.GetFileName(args[0]));
            foreach (var input in session.InputMetadata)
                Console.WriteLine("IN  " + input.Key + " : " + string.Join(",", input.Value.Dimensions) + " " + input.Value.ElementType);
            foreach (var output in session.OutputMetadata)
                Console.WriteLine("OUT " + output.Key + " : " + string.Join(",", output.Value.Dimensions) + " " + output.Value.ElementType);
        }
    }
}