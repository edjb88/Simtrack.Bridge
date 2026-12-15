using System;

namespace Simtrack.Kinect
{
    /// <summary>
    /// Confianza por eje derivada de la calidad base y del yaw actual.
    /// UNIDADES: todos los angulos de este archivo estan en GRADOS. Los
    /// estimadores del host (TryEstimateYuNet, PnP y los filtros) emiten
    /// grados; aqui no se debe convertir a radianes jamas. El bug original
    /// multiplicaba el yaw (ya en grados) por 180/pi otra vez, asi que con
    /// |yaw| &gt; ~1,3 grado qPitch caia a su suelo (0,25) y con |yaw| &gt; ~1,05
    /// grado qRoll caia al suyo (0,15) en practicamente toda sesion.
    /// </summary>
    internal static class AxisConfidence
    {
        /// <summary>
        /// Multiplicador de confianza para pitch. <paramref name="yawDeg"/> es el
        /// yaw actual EN GRADOS (no radianes); el signo no importa (se usa el
        /// valor absoluto). Penalizacion lineal desde 1,0 en 0 grados hasta un
        /// suelo de 0,25 en 75 grados.
        /// </summary>
        public static double PitchFactor(double yawDeg)
        {
            double a = Math.Abs(yawDeg);
            return Math.Max(0.25, Math.Min(1.0, 1.0 - a / 75.0));
        }

        /// <summary>
        /// Multiplicador de confianza para roll. <paramref name="yawDeg"/> es el
        /// yaw actual EN GRADOS (no radianes); el signo no importa (se usa el
        /// valor absoluto). Penalizacion lineal desde 0,85 en 0 grados hasta un
        /// suelo de 0,15 en 60 grados (el roll es el eje mas debil).
        /// </summary>
        public static double RollFactor(double yawDeg)
        {
            double a = Math.Abs(yawDeg);
            return 0.85 * Math.Max(0.15, Math.Min(1.0, 1.0 - a / 60.0));
        }
    }
}