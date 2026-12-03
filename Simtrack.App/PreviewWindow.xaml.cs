using System;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using System.Windows;
using System.Windows.Media.Imaging;

namespace Simtrack.App;

public partial class PreviewWindow : Window
{
    private const int PreviewPort = 4249;

    private readonly CancellationTokenSource _cancellation = new();
    private Thread? _thread;

    public PreviewWindow()
    {
        InitializeComponent();

        _thread = new Thread(ReceiveLoop) { IsBackground = true };
        _thread.Start();

        Closed += (_, _) => _cancellation.Cancel();
    }

    private void ReceiveLoop()
    {
        while (!_cancellation.IsCancellationRequested)
        {
            try
            {
                using var client = new TcpClient();
                client.Connect("127.0.0.1", PreviewPort);

                Dispatcher.Invoke(() => StatusText.Text = "Recibiendo imagen del Kinect…");

                using NetworkStream stream = client.GetStream();
                var lengthBuffer = new byte[4];

                while (!_cancellation.IsCancellationRequested)
                {
                    if (!ReadExact(stream, lengthBuffer, 4))
                        break;

                    int length = BitConverter.ToInt32(lengthBuffer, 0);

                    if (length <= 0 || length > 4 * 1024 * 1024)
                        break;

                    var jpeg = new byte[length];

                    if (!ReadExact(stream, jpeg, length))
                        break;

                    BitmapImage? image = null;

                    try
                    {
                        using var memory = new MemoryStream(jpeg);
                        image = new BitmapImage();
                        image.BeginInit();
                        image.CacheOption = BitmapCacheOption.OnLoad;
                        image.StreamSource = memory;
                        image.EndInit();
                        image.Freeze();
                    }
                    catch
                    {
                        image = null;
                    }

                    if (image is not null)
                        Dispatcher.Invoke(() => PreviewImage.Source = image);
                }
            }
            catch
            {
                // El puente no esta escuchando: se reintenta.
            }

            Dispatcher.Invoke(() => StatusText.Text = "Sin imagen. Reintentando en 1 s…");
            Thread.Sleep(1000);
        }
    }

    private static bool ReadExact(NetworkStream stream, byte[] buffer, int count)
    {
        int read = 0;

        while (read < count)
        {
            int chunk = stream.Read(buffer, read, count - read);

            if (chunk <= 0)
                return false;

            read += chunk;
        }

        return true;
    }
}
