using System;
using System.Reflection;
using System.Threading;
using Microsoft.Kinect;
using Microsoft.Kinect.Toolkit.FaceTracking;

internal static class SkelTest
{
    private static byte[] _color;
    private static short[] _depth;
    private static int _colorFrames;
    private static int _depthFrames;

    private static void Main()
    {
        var sensor = KinectSensor.KinectSensors[0];
        sensor.ColorStream.Enable(ColorImageFormat.RgbResolution640x480Fps30);
        sensor.DepthStream.Enable(DepthImageFormat.Resolution640x480Fps30);

        sensor.ColorFrameReady += (s, e) =>
        {
            using (ColorImageFrame f = e.OpenColorImageFrame())
            {
                if (f == null) return;
                if (_color == null) _color = new byte[f.PixelDataLength];
                f.CopyPixelDataTo(_color);
                Interlocked.Increment(ref _colorFrames);
            }
        };

        sensor.DepthFrameReady += (s, e) =>
        {
            using (DepthImageFrame f = e.OpenDepthImageFrame())
            {
                if (f == null) return;
                if (_depth == null) _depth = new short[f.PixelDataLength];
                f.CopyPixelDataTo(_depth);
                Interlocked.Increment(ref _depthFrames);
            }
        };

        sensor.Start();
        Thread.Sleep(1500);

        FaceTracker tracker = null;

        try
        {
            tracker = new FaceTracker(sensor);
            Console.WriteLine("FaceTracker creado.");
        }
        catch (Exception ex)
        {
            Console.WriteLine("FaceTracker no disponible: " + ex.Message);
            sensor.Stop();
            return;
        }

        // Esqueleto sintetico: se parte de un Skeleton vacio, se le engancha
        // una JointCollection y se colocan cabeza y hombros a mano.
        var skeleton = new Skeleton();

        var ctor = typeof(JointCollection).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance);
        Console.WriteLine("ctors JointCollection: " + ctor.Length);

        if (ctor.Length == 0)
        {
            Console.WriteLine("No hay constructor interno: no se puede crear el esqueleto.");
            sensor.Stop();
            return;
        }

        var jointsProperty = typeof(Skeleton).GetProperty("Joints");

        try
        {
            var collection = (JointCollection)ctor[0].Invoke(new object[] { skeleton });
            jointsProperty.SetValue(skeleton, collection);
        }
        catch (Exception ex)
        {
            Console.WriteLine("No se pudo crear JointCollection: " + ex.Message);
            sensor.Stop();
            return;
        }

        var joints = (JointCollection)jointsProperty.GetValue(skeleton);

        Joint head = joints[JointType.Head];
        head.Position = new SkeletonPoint { X = 0f, Y = 0.2f, Z = 1.5f };
        head.TrackingState = JointTrackingState.Tracked;
        joints[JointType.Head] = head;

        Joint neck = joints[JointType.ShoulderCenter];
        neck.Position = new SkeletonPoint { X = 0f, Y = 0f, Z = 1.5f };
        neck.TrackingState = JointTrackingState.Tracked;
        joints[JointType.ShoulderCenter] = neck;

        typeof(Skeleton).GetProperty("TrackingState").SetValue(skeleton, SkeletonTrackingState.Tracked);
        Console.WriteLine("Esqueleto sintetico creado (cabeza en 0, 0.2, 1.5).");

        for (var attempt = 0; attempt < 10; attempt++)
        {
            Thread.Sleep(500);

            if (_color == null || _depth == null)
            {
                Console.WriteLine("intento " + attempt + ": sin fotogramas aun");
                continue;
            }

            try
            {
                FaceTrackFrame frame = tracker.Track(
                    ColorImageFormat.RgbResolution640x480Fps30,
                    _color,
                    DepthImageFormat.Resolution640x480Fps30,
                    _depth,
                    skeleton);

                Console.WriteLine("intento " + attempt + ": TrackSuccessful=" + frame.TrackSuccessful +
                                  " caras=" + (frame.FaceRect == null ? 0 : 1));

                if (frame.TrackSuccessful)
                {
                    Console.WriteLine("rotacion: " + frame.Rotation);
                    break;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("intento " + attempt + ": excepcion " + ex.GetType().Name + " " + ex.Message);
            }
        }

        sensor.Stop();
    }
}
