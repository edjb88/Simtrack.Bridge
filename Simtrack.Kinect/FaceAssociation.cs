using System;

namespace Simtrack.Kinect
{
    /// <summary>
    /// Capa de asociacion de candidatos de YuNet (FASE 2, punto 2.2 del plan
    /// maestro). La deteccion se limita a proponer cajas; esta capa decide cual
    /// es la cara del usuario que se sigue, combinando:
    ///   - distancia al ultimo centro conocido (hint), normalizada por el
    ///     tamano de referencia de la cara (termino dominante),
    ///   - consistencia de tamano con la cara anterior (penaliza saltos de
    ///     escala; puerta dura fuera de [SizeRatioMin, SizeRatioMax]),
    ///   - confianza de YuNet (columna 5 de la deteccion).
    /// Sin hint (arranque o perdida larga) se elige la caja mayor, que es la
    /// heuristica historica. Si todas las cajas quedan fuera de la puerta de
    /// distancia, tambien se cae a la mayor (comportamiento previo intacto).
    ///
    /// Antes la seleccion era "la mas cercana al hint" o "la mayor", sin usar
    /// la confianza de YuNet ni la consistencia de tamano: con dos caras en
    /// cuadro podia engancha la pequena cercana o la grande ajena.
    /// </summary>
    internal static class FaceAssociation
    {
        /// <summary>Distancia maxima al hint para considerar un candidato (px).</summary>
        public const double HintMaxDistancePx = 260;

        /// <summary>Relacion de areas fuera de esta ventana penaliza fuerte.</summary>
        public const double SizeRatioMin = 0.35;
        public const double SizeRatioMax = 2.8;

        /// <summary>
        /// Indice de la caja elegida, o -1 si no hay candidatas.
        /// </summary>
        /// <param name="boxCount">Numero de candidatas.</param>
        /// <param name="boxes">4 floats por candidata: x, y, w, h en px de frame.</param>
        /// <param name="scores">Confianza de YuNet por candidata (puede ser null).</param>
        /// <param name="hintX">Centro conocido anterior (NaN si no hay hint).</param>
        /// <param name="hintY">Centro conocido anterior (NaN si no hay hint).</param>
        /// <param name="prevW">Ancho de la cara anterior en px (0 si desconocido).</param>
        /// <param name="prevH">Alto de la cara anterior en px (0 si desconocido).</param>
        public static int Select(int boxCount, float[] boxes, double[] scores,
            double hintX, double hintY, double prevW, double prevH)
        {
            if (boxCount <= 0 || boxes == null)
                return -1;

            // Heuristica historica: la caja mayor (arranque y respaldo).
            int largest = 0;
            double largestArea = -1;

            for (var r = 0; r < boxCount; r++)
            {
                double area = boxes[r * 4 + 2] * (double)boxes[r * 4 + 3];
                if (area > largestArea)
                {
                    largestArea = area;
                    largest = r;
                }
            }

            bool hasHint = !double.IsNaN(hintX) && !double.IsNaN(hintY);
            if (!hasHint)
                return largest;

            // Referencia de tamano: la cara anterior cuando se conoce; si no,
            // solo se usa la distancia (comportamiento anterior).
            double refW = prevW;
            double refArea = refW > 0 && prevH > 0 ? refW * prevH : 0;
            double refDist = refW > 0 ? refW : 40.0;

            // Puerta consciente de escala (T2): con una cara grande (cercana)
            // los 260 px absolutos quedan cortos en movimiento rapido y la
            // cara correcta quedaba fuera de puerta. La puerta escala con el
            // tamano de referencia, con suelo de 260 px (para caras lejanas
            // sigue mandando tamano y confianza) y techo de 520 px.
            double gatePx = HintMaxDistancePx;

            if (refW > 0)
            {
                double refSize = prevH > refW ? prevH : refW;
                gatePx = refSize * 2.6;
                if (gatePx < HintMaxDistancePx) gatePx = HintMaxDistancePx;
                if (gatePx > 520) gatePx = 520;
            }

            int best = -1;
            double bestCost = double.MaxValue;

            for (var r = 0; r < boxCount; r++)
            {
                double cx = boxes[r * 4 + 0] + boxes[r * 4 + 2] / 2.0;
                double cy = boxes[r * 4 + 1] + boxes[r * 4 + 3] / 2.0;
                double dx = cx - hintX;
                double dy = cy - hintY;
                double dist = Math.Sqrt(dx * dx + dy * dy);

                // Puerta dura de distancia: mas lejos que esto, no es nuestra cara.
                if (dist > gatePx)
                    continue;

                double cost = dist / refDist;

                if (refArea > 0)
                {
                    double area = boxes[r * 4 + 2] * (double)boxes[r * 4 + 3];
                    double ratio = area / refArea;

                    if (ratio < SizeRatioMin || ratio > SizeRatioMax)
                        cost += 2.0;
                    else
                        cost += 0.5 * Math.Abs(Math.Log(ratio));
                }

                if (scores != null && r < scores.Length)
                    cost += 0.5 * (1.0 - scores[r]);

                if (cost < bestCost)
                {
                    bestCost = cost;
                    best = r;
                }
            }

            // Todas fuera de la puerta: respaldo historico (la mayor).
            return best >= 0 ? best : largest;
        }
    }
}