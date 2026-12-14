using System;

namespace Simtrack.Kinect
{
    /// <summary>
    /// Matematicas minimas de cuaterniones para el filtro rotacional.
    /// Convencion del host: R = Ry(yaw) * Rx(pitch) * Rz(roll), angulos en grados.
    /// </summary>
    public static class RotationMath
    {
        private static double Clamp(double v, double lo, double hi)
        {
            return v < lo ? lo : (v > hi ? hi : v);
        }

        /// <summary>Euler (grados) -> cuaternion (w, x, y, z).</summary>
        public static void FromEuler(double yawDeg, double pitchDeg, double rollDeg,
            out double w, out double x, out double y, out double z)
        {
            double h = Math.PI / 360.0;
            double cy = Math.Cos(yawDeg * h), sy = Math.Sin(yawDeg * h);
            double cp = Math.Cos(pitchDeg * h), sp = Math.Sin(pitchDeg * h);
            double cr = Math.Cos(rollDeg * h), sr = Math.Sin(rollDeg * h);

            // Convencion del host: R = Rz(roll) * Ry(yaw) * Rx(pitch) ->
            // q = qz * qy * qx.
            double aw = cr * cy, ax = -sr * sy, ay = cr * sy, az = sr * cy;
            w = aw * cp - ax * sp;
            x = aw * sp + ax * cp;
            y = ay * cp + az * sp;
            z = -ay * sp + az * cp;

            Normalize(ref w, ref x, ref y, ref z);
        }

        /// <summary>Cuaternion -> Euler (grados) con la misma convencion del host.</summary>
        public static void ToEuler(double w, double x, double y, double z,
            out double yawDeg, out double pitchDeg, out double rollDeg)
        {
            Normalize(ref w, ref x, ref y, ref z);

            double r00 = 1.0 - 2.0 * (y * y + z * z);
            double r10 = 2.0 * (x * y + w * z);
            double r20 = 2.0 * (x * z - w * y);
            double r21 = 2.0 * (y * z + w * x);
            double r22 = 1.0 - 2.0 * (x * x + y * y);

            const double toDeg = 180.0 / Math.PI;
            yawDeg = Math.Atan2(-r20, Math.Sqrt(r21 * r21 + r22 * r22)) * toDeg;
            pitchDeg = Math.Atan2(r21, r22) * toDeg;
            rollDeg = Math.Atan2(r10, r00) * toDeg;
        }

        /// <summary>Slerp por el camino corto (t = 0 -> q0, t = 1 -> q1).</summary>
        public static void Slerp(double w0, double x0, double y0, double z0,
            double w1, double x1, double y1, double z1, double t,
            out double w, out double x, out double y, out double z)
        {
            double dot = w0 * w1 + x0 * x1 + y0 * y1 + z0 * z1;

            if (dot < 0.0)
            {
                w1 = -w1; x1 = -x1; y1 = -y1; z1 = -z1;
                dot = -dot;
            }

            dot = Clamp(dot, -1.0, 1.0);

            if (dot > 0.9995)
            {
                w = w0 + (w1 - w0) * t;
                x = x0 + (x1 - x0) * t;
                y = y0 + (y1 - y0) * t;
                z = z0 + (z1 - z0) * t;
                Normalize(ref w, ref x, ref y, ref z);
                return;
            }

            double theta = Math.Acos(dot);
            double sinTheta = Math.Sin(theta);
            double a = Math.Sin((1.0 - t) * theta) / sinTheta;
            double b = Math.Sin(t * theta) / sinTheta;

            w = a * w0 + b * w1;
            x = a * x0 + b * x1;
            y = a * y0 + b * y1;
            z = a * z0 + b * z1;
            Normalize(ref w, ref x, ref y, ref z);
        }

        /// <summary>
        /// Pasa una rotacion medida en la camara a la referencia de la pantalla
        /// con el motor inclinado tiltDeg (positivo = camara hacia arriba):
        /// R_mundo = Rx(tilt) * R_camara. Angulos en grados.
        /// </summary>
        public static void CompensateTiltDeg(double tiltDeg,
            ref double yawDeg, ref double pitchDeg, ref double rollDeg)
        {
            if (Math.Abs(tiltDeg) < 0.01)
                return;

            double w, x, y, z;
            FromEuler(yawDeg, pitchDeg, rollDeg, out w, out x, out y, out z);

            double h = tiltDeg * Math.PI / 360.0;
            double ct = Math.Cos(h), st = Math.Sin(h);

            // q_tilt = Rx(tilt) = (ct, st, 0, 0); q_mundo = q_tilt * q
            double aw = ct * w - st * x;
            double ax = ct * x + st * w;
            double ay = ct * y - st * z;
            double az = ct * z + st * y;

            ToEuler(aw, ax, ay, az, out yawDeg, out pitchDeg, out rollDeg);
        }

        /// <summary>p_mundo = Rx(tilt) * p_camara (cm), tilt en grados.</summary>
        public static void RotateTiltPositionDeg(double tiltDeg, ref double x, ref double y, ref double z)
        {
            if (Math.Abs(tiltDeg) < 0.01)
                return;

            double t = tiltDeg * Math.PI / 180.0;
            double ct = Math.Cos(t), st = Math.Sin(t);
            double ny = ct * y - st * z;
            double nz = st * y + ct * z;
            y = ny;
            z = nz;
        }

        private static void Normalize(ref double w, ref double x, ref double y, ref double z)
        {
            double n = Math.Sqrt(w * w + x * x + y * y + z * z);

            if (n < 1e-12)
            {
                w = 1.0; x = 0.0; y = 0.0; z = 0.0;
                return;
            }

            w /= n; x /= n; y /= n; z /= n;
        }
    }

    /// <summary>
    /// Filtro adaptativo sobre cuaterniones (slerp con corte One Euro): al estar
    /// quieto suaviza fuerte; al moverse la velocidad angular sube el corte. Al
    /// interpolar la rotacion completa no acopla ejes ni salta en el wrap.
    /// </summary>
    public sealed class QuaternionOneEuro
    {
        private double _w = 1.0, _x, _y, _z;
        private double _speedHat;
        private bool _ready;

        public void Reset()
        {
            _ready = false;
            _w = 1.0; _x = 0.0; _y = 0.0; _z = 0.0;
            _speedHat = 0.0;
        }

        public void Update(double yawDeg, double pitchDeg, double rollDeg, double dtSeconds,
            double minCutoff, double beta, double dCutoff,
            out double outYawDeg, out double outPitchDeg, out double outRollDeg)
        {
            double nw, nx, ny, nz;
            RotationMath.FromEuler(yawDeg, pitchDeg, rollDeg, out nw, out nx, out ny, out nz);

            if (!_ready)
            {
                _w = nw; _x = nx; _y = ny; _z = nz;
                _speedHat = 0.0;
                _ready = true;
            }
            else
            {
                double dt = dtSeconds;
                if (dt < 0.001) dt = 0.001;
                if (dt > 0.2) dt = 0.2;

                double dot = _w * nw + _x * nx + _y * ny + _z * nz;
                if (dot < 0.0) dot = -dot;

                double angle = 2.0 * Math.Acos(dot > 1.0 ? 1.0 : dot);
                // Velocidad en grados/s, suavizada con dCutoff igual que el One
                // Euro en Euler (sin esto, el ruido dispara el corte y no filtra).
                double speed = angle * 180.0 / Math.PI / dt;
                double tauD = 1.0 / (2.0 * Math.PI * dCutoff);
                double alphaD = 1.0 / (1.0 + tauD / dt);
                _speedHat = _speedHat + alphaD * (speed - _speedHat);

                double cutoff = minCutoff + beta * Math.Abs(_speedHat);
                if (cutoff < 0.01) cutoff = 0.01;

                double tau = 1.0 / (2.0 * Math.PI * cutoff);
                double alpha = 1.0 / (1.0 + tau / dt);
                if (alpha < 0.0001) alpha = 0.0001;
                if (alpha > 1.0) alpha = 1.0;

                double ow, ox, oy, oz;
                RotationMath.Slerp(_w, _x, _y, _z, nw, nx, ny, nz, alpha, out ow, out ox, out oy, out oz);
                _w = ow; _x = ox; _y = oy; _z = oz;
            }

            RotationMath.ToEuler(_w, _x, _y, _z, out outYawDeg, out outPitchDeg, out outRollDeg);
        }
    }
}
