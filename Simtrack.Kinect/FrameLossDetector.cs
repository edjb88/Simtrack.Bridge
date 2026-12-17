using System;
using System.Threading;

namespace Simtrack.Kinect
{

/// <summary>
/// Deteccion de perdida de frames a partir de los timestamps nativos del
/// sensor (riesgos 5-6 de la auditoría de captura, docs/AUDITORIA_CAPTURA.md
/// §10). El callback de libfreenect trae un timestamp en ms del reloj del
/// dispositivo; un hueco mayor que el periodo esperado implica frames perdidos
/// en el flujo (USB, driver o el propio sensor).
///
/// Reglas: el primer timestamp no compara nada; un hueco de hasta 1.5
/// periodos se ignora como jitter; el resto se traduce a frames faltantes
/// redondeando el hueco por el periodo y restando el propio frame. El
/// contador es acumulado y monotono para poder auditarlo en telemetria.
///
/// Duplicados medidos en vivo (PRUEBAS 41): libfreenect puede entregar el
/// mismo frame dos veces con el mismo timestamp (hueco 0 seguido de un
/// hueco de 2 periodos). Ese patron es una entrega duplicada, no una
/// perdida: se marca el duplicado y el salto de 2 periodos siguiente se
/// ignora. Una perdida real (salto de 2 periodos sin duplicado previo) si
/// cuenta.
/// </summary>
public sealed class FrameLossDetector
{
    private readonly long _periodMs;
    private long _lastTs = -1;
    private long _dropped;
    private bool _dupPending;

    public FrameLossDetector(long periodMs)
    {
        _periodMs = periodMs;
    }

    /// <summary>Frames perdidos acumulados.</summary>
    public long Dropped
    {
        get { return Interlocked.Read(ref _dropped); }
    }

    /// <summary>
    /// Registra un timestamp nativo y devuelve los frames perdidos en este
    /// paso (0 en el primer frame y en huecos dentro del jitter).
    /// </summary>
    public long Feed(long nativeTsMs)
    {
        if (_lastTs < 0)
        {
            _lastTs = nativeTsMs;
            return 0;
        }

        long gap = nativeTsMs - _lastTs;
        _lastTs = nativeTsMs;

        if (gap <= 0)
        {
            _dupPending = true;
            return 0;
        }

        double units = gap / (double)_periodMs;

        if (units <= 1.5)
        {
            _dupPending = false;
            return 0;
        }

        // Patron duplicado: hueco 0 seguido de 2 periodos es la entrega
        // repetida de un frame, no un frame perdido.
        if (_dupPending && units <= 2.5)
        {
            _dupPending = false;
            return 0;
        }

        _dupPending = false;
        long lost = (long)Math.Round(units) - 1;
        Interlocked.Add(ref _dropped, lost);
        return lost;
    }
}
}
