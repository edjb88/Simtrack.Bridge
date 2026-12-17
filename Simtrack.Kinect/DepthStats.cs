using System;
using System.Collections.Generic;

namespace Simtrack.Kinect
{
    /// <summary>
    /// Estadisticas robustas de profundidad sobre la region facial (FASE 3 del
    /// plan maestro, «profundidad auxiliar»): mediana + MAD + razon de
    /// validez (muestras validas entre los pixeles de la region).
    ///
    /// La mediana ya era la estadistica robusta de siempre; lo que faltaba era
    /// una metrica de validez independiente del recuento absoluto: una region
    /// grande con 20 muestras sueltas es ruido, no una medida. Con la razon de
    /// validez por debajo de MinValidity la medida se descarta (la Z cae al
    /// respaldo actual: ultimo valor o tamano de cara).
    ///
    /// Filtro de rango 400-2000 mm: solo distancias de cabeza; el fondo se
    /// descarta como antes.
    /// </summary>
    internal static class DepthStats
    {
        /// <summary>Minimo de muestras validas para publicar una medida.</summary>
        public const int MinSamples = 20;

        /// <summary>Minima razon de validez (muestras validas / pixeles de region).</summary>
        public const double MinValidity = 0.10;

        /// <summary>
        /// Mediana robusta en mm de la region centrada en (cx, cy) de la
        /// profundidad (coordenadas de la imagen de profundidad), o 0 si no hay
        /// suficientes muestras validas o la region esta mayormente invalida.
        /// </summary>
        /// <param name="depth">Plano de profundidad en mm.</param>
        /// <param name="dw">Ancho de la imagen de profundidad.</param>
        /// <param name="dh">Alto de la imagen de profundidad.</param>
        /// <param name="cx">Centro de la region en x (px de profundidad).</param>
        /// <param name="cy">Centro de la region en y (px de profundidad).</param>
        /// <param name="halfW">Semiancho de la region (px de profundidad).</param>
        /// <param name="halfH">Semialto de la region (px de profundidad).</param>
        /// <param name="mad">Desviacion media absoluta respecto a la mediana.</param>
        /// <param name="samplesUsed">Numero de muestras validas halladas.</param>
        /// <param name="validity">Razon de validez de la region (0-1).</param>
        public static int MedianRegion(short[] depth, int dw, int dh,
            int cx, int cy, int halfW, int halfH,
            out double mad, out int samplesUsed, out double validity)
        {
            mad = 999;
            samplesUsed = 0;
            validity = 0;

            if (depth == null || dw <= 0 || dh <= 0)
                return 0;

            int x0 = Math.Max(0, cx - halfW);
            int x1 = Math.Min(dw, cx + halfW);
            int y0 = Math.Max(0, cy - halfH);
            int y1 = Math.Min(dh, cy + halfH);

            int region = (x1 - x0) * (y1 - y0);
            if (region <= 0)
                return 0;

            var samples = new List<int>(512);

            for (var y = y0; y < y1; y++)
            {
                int row = y * dw;

                for (var x = x0; x < x1; x++)
                {
                    int mm = depth[row + x];

                    // Solo distancias de cabeza (0,4-2,0 m): el fondo se descarta.
                    if (mm > 400 && mm < 2000)
                        samples.Add(mm);
                }
            }

            samplesUsed = samples.Count;
            validity = samples.Count / (double)region;

            if (samples.Count < MinSamples || validity < MinValidity)
                return 0;

            samples.Sort();
            int median = samples[samples.Count / 2];

            long deviation = 0;

            foreach (var sample in samples)
                deviation += Math.Abs(sample - median);

            mad = deviation / (double)samples.Count;
            return median;
        }
    }
}