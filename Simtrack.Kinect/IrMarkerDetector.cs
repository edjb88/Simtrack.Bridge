using System;

namespace Simtrack.Kinect
{
    /// <summary>Punto brillante detectado en la imagen IR (candidato a marcador reflectante).</summary>
    public struct IrMarker
    {
        public double X;
        public double Y;
        public int Area;
        public byte Peak;
    }

    /// <summary>
    /// Detector minimo de marcas brillantes sobre la imagen IR (8 bits): umbral
    /// alto, componentes conexas (4 vecinos) y centroide. Los marcadores
    /// retrorreflectantes del clip aparecen practicamente saturados cuando les da
    /// el proyector IR del Kinect. Sin OpenCV para poder probarlo en Simtrack.Tests.
    /// </summary>
    public static class IrMarkerDetector
    {
        private static byte[] _seen;
        private static int[] _stack;

        /// <summary>
        /// Devuelve en <paramref name="result"/> las componentes de al menos
        /// <paramref name="minArea"/> pixeles y como mucho <paramref name="maxArea"/>,
        /// ordenadas por area descendente (hasta result.Length). Devuelve cuantas.
        /// </summary>
        public static int Detect(byte[] gray, int width, int height, int threshold, int minArea, int maxArea, IrMarker[] result)
        {
            if (gray == null || result == null || result.Length == 0 || width <= 0 || height <= 0 || gray.Length < width * height)
                return 0;

            int total = width * height;
            // Buffers reutilizables entre frames: a 30 fps, asignar 640x480
            // por frame serian ~45 MB/s de basura.
            if (_seen == null || _seen.Length < total)
            {
                _seen = new byte[total];
                _stack = new int[total];
            }
            byte[] seen = _seen;
            int[] stack = _stack;
            Array.Clear(seen, 0, total);
            int found = 0;

            for (int start = 0; start < total; start++)
            {
                if (seen[start] != 0 || gray[start] < threshold)
                    continue;

                int top = 0;
                stack[top++] = start;
                seen[start] = 1;

                long sumX = 0, sumY = 0;
                int area = 0;
                byte peak = 0;

                while (top > 0)
                {
                    int p = stack[--top];
                    int px = p % width;
                    int py = p / width;

                    sumX += px;
                    sumY += py;
                    area++;

                    if (gray[p] > peak)
                        peak = gray[p];

                    if (px > 0)
                    {
                        int q = p - 1;
                        if (seen[q] == 0 && gray[q] >= threshold) { seen[q] = 1; stack[top++] = q; }
                    }

                    if (px < width - 1)
                    {
                        int q = p + 1;
                        if (seen[q] == 0 && gray[q] >= threshold) { seen[q] = 1; stack[top++] = q; }
                    }

                    if (py > 0)
                    {
                        int q = p - width;
                        if (seen[q] == 0 && gray[q] >= threshold) { seen[q] = 1; stack[top++] = q; }
                    }

                    if (py < height - 1)
                    {
                        int q = p + width;
                        if (seen[q] == 0 && gray[q] >= threshold) { seen[q] = 1; stack[top++] = q; }
                    }
                }

                if (area < minArea || area > maxArea)
                    continue;

                IrMarker marker;
                marker.X = sumX / (double)area;
                marker.Y = sumY / (double)area;
                marker.Area = area;
                marker.Peak = peak;

                // Insercion ordenada por area descendente.
                int pos = found < result.Length ? found : result.Length - 1;

                while (pos > 0 && result[pos - 1].Area < area)
                {
                    result[pos] = result[pos - 1];
                    pos--;
                }

                result[pos] = marker;

                if (found < result.Length)
                    found++;
            }

            return found;
        }
    }
}
