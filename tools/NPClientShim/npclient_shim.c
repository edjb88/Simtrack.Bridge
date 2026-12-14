/*
 * NPClient64.dll - puente entre la memoria de FreeTrack y el SDK de TrackIR.
 *
 * Assetto Corsa EVO no lee FT_SharedMem: carga NPClient64.dll desde
 * HKLM\SOFTWARE\NaturalPoint\NATURALPOINT\NPClient Location. Esta DLL
 * implementa ese SDK (solo lo que usa el juego) leyendo la pose de
 * Simtrack.App de FT_SharedMem.
 *
 * Unidades TrackIR: enteros con signo de 14 bits (+/-16383) que equivalen a
 * +/-180 grados y +/-50 cm. Las rotaciones van con el signo de la regla de la
 * mano derecha (el juego las niega al leerlas, como en el ejemplo oficial).
 *
 * Compilar (MSYS2 UCRT64):
 *   gcc -shared -o NPClient64.dll npclient_shim.c -Wl,--kill-at
 */
#include <windows.h>
#include <string.h>
#include <stdio.h>
#include <math.h>

#define NP_MAX_VALUE    16383.0f
#define NP_MAX_ROTATION 180.0f
#define NP_MAX_TRANSLATION 50.0f

typedef struct tagTrackIRData
{
    unsigned short Status;
    unsigned short FrameSignature;
    unsigned long  IOData;
    float Roll;
    float Pitch;
    float Yaw;
    float X;
    float Y;
    float Z;
} TRACKIRDATA;

typedef struct tagTrackIRSignature
{
    char DllSignature[200];
    char AppSignature[200];
} TRACKIRSIGNATURE;

/* Firma exacta que espera el juego (cadenas del exe, con espacio inicial). */
static const char *APP_SIG =
    "hardware camera\n software processing data\n track user movement\n\n Copyright EyeControl Technologies";
static const char *DLL_SIG =
    "precise head tracking\n put your head into the game\n now go look around\n\n Copyright EyeControl Technologies";

static HANDLE g_map = NULL;
static const void *g_view = NULL;
static unsigned short g_frame = 0;
static int g_started = 0;

/* Log: ruta y fichero se abren una sola vez (antes se hacia fopen/fclose en
   cada llamada dentro del proceso del juego). Log=0 en el ini lo desactiva. */
static int g_log_enabled = 1;
static int g_log_tried = 0;
static char g_log_path[MAX_PATH];
static FILE *g_log = NULL;

/* signos configurables por si en el juego algun eje sale al reves */

#include <stdarg.h>

static void logline(const char *fmt, ...)
{
    char line[512];
    va_list ap;

    if (!g_log_enabled)
        return;

    if (!g_log_tried)
    {
        HMODULE mod = NULL;
        char *slash;

        g_log_tried = 1;

        if (!GetModuleHandleExA(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS |
                                GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                                (LPCSTR)&logline, &mod))
            return;
        if (!GetModuleFileNameA(mod, g_log_path, MAX_PATH))
            return;

        slash = strrchr(g_log_path, '\\');
        if (!slash) return;

        strcpy(slash + 1, "npclient_log.txt");
        g_log = fopen(g_log_path, "a");
    }

    if (!g_log)
        return;

    va_start(ap, fmt);
    vsnprintf(line, sizeof(line), fmt, ap);
    va_end(ap);

    fputs(line, g_log);
    fputc('\n', g_log);
    fflush(g_log);
}

static float g_sign[6] = { 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f }; /* yaw pitch roll x y z */

/* Suavizado (ms de constante de tiempo) y zona muerta por eje.
   El tracking por cara tiembla ~1-2 grados; sin esto la camara del juego vibra. */
static double g_smooth_ms = 90.0;
static float g_dead_rot = 0.35f;   /* grados */
static float g_dead_pos = 0.15f;   /* cm   */

static int   g_filt_init = 0;
static float g_f[6] = { 0, 0, 0, 0, 0, 0 };
static unsigned long long g_filt_tick = 0;

static void load_signs(void)
{
    char path[MAX_PATH];
    HMODULE mod = NULL;

    if (!GetModuleHandleExA(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS |
                            GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                            (LPCSTR)&load_signs, &mod))
        return;

    if (!GetModuleFileNameA(mod, path, MAX_PATH))
        return;

    char *slash = strrchr(path, '\\');
    if (!slash) return;
    strcpy(slash + 1, "npclient_shim.ini");

    FILE *f = fopen(path, "r");
    if (!f) return;

    char line[128];
    while (fgets(line, sizeof(line), f))
    {
        float v;
        if (sscanf(line, "SignYaw=%f", &v) == 1) g_sign[0] = v;
        else if (sscanf(line, "SignPitch=%f", &v) == 1) g_sign[1] = v;
        else if (sscanf(line, "SignRoll=%f", &v) == 1) g_sign[2] = v;
        else if (sscanf(line, "SignX=%f", &v) == 1) g_sign[3] = v;
        else if (sscanf(line, "SignY=%f", &v) == 1) g_sign[4] = v;
        else if (sscanf(line, "SignZ=%f", &v) == 1) g_sign[5] = v;
        else if (sscanf(line, "SmoothMs=%f", &v) == 1) g_smooth_ms = v;
        else if (sscanf(line, "DeadzoneRot=%f", &v) == 1) g_dead_rot = v;
        else if (sscanf(line, "DeadzonePos=%f", &v) == 1) g_dead_pos = v;
        else if (sscanf(line, "Log=%f", &v) == 1) g_log_enabled = (v != 0.0f);
    }
    fclose(f);
}

static void ensure_map(void)
{
    if (g_view != NULL)
        return;

    g_map = OpenFileMappingA(FILE_MAP_READ, FALSE, "FT_SharedMem");
    if (g_map == NULL)
        return;

    g_view = MapViewOfFile(g_map, FILE_MAP_READ, 0, 0, 108);
}

static float clampf(float v, float lo, float hi)
{
    return v < lo ? lo : (v > hi ? hi : v);
}

/* FT_SharedMem: DataID, CamW, CamH, yaw,pitch,roll (rad), x,y,z (cm) */
static void read_pose(float *yawDeg, float *pitchDeg, float *rollDeg,
                      float *xcm, float *ycm, float *zcm)
{
    const unsigned char *p = (const unsigned char *)g_view;
    float yaw, pitch, roll, x, y, z;

    *yawDeg = *pitchDeg = *rollDeg = 0.0f;
    *xcm = *ycm = *zcm = 0.0f;

    if (p == NULL)
        return;

    memcpy(&yaw, p + 12, 4);
    memcpy(&pitch, p + 16, 4);
    memcpy(&roll, p + 20, 4);
    memcpy(&x, p + 24, 4);
    memcpy(&y, p + 28, 4);
    memcpy(&z, p + 32, 4);

    *yawDeg = yaw * 180.0f / 3.14159265f;
    *pitchDeg = pitch * 180.0f / 3.14159265f;
    *rollDeg = roll * 180.0f / 3.14159265f;
    *xcm = x;
    *ycm = y;
    *zcm = z;
}

static unsigned short next_frame(void)
{
    g_frame++;
    if (g_frame > 32760) g_frame = 1;
    return g_frame;
}

__declspec(dllexport) int NPClient_Init(LPCWSTR path)
{
    logline("NPClient_Init");
    (void)path;
    ensure_map();
    load_signs();
    return 0;
}

__declspec(dllexport) int NP_RegisterWindowHandle(HWND hwnd)
{
    logline("NP_RegisterWindowHandle %p", (void*)hwnd);
    (void)hwnd;
    return 0;
}

__declspec(dllexport) int NP_UnregisterWindowHandle(void)
{
    logline("NP_UnregisterWindowHandle");
    return 0;
}

__declspec(dllexport) int NP_RegisterProgramProfileID(unsigned short id)
{
    logline("NP_RegisterProgramProfileID %d", (int)id);
    (void)id;
    return 0;
}

__declspec(dllexport) int NP_QueryVersion(unsigned short *version)
{
    logline("NP_QueryVersion");
    if (version) *version = (5 << 8) | 5;
    return 0;
}

__declspec(dllexport) int NP_RequestData(unsigned int fields)
{
    logline("NP_RequestData %u", fields);
    (void)fields;
    return 0;
}

__declspec(dllexport) int NP_GetSignature(TRACKIRSIGNATURE *sig)
{
    logline("NP_GetSignature");
    if (!sig) return 0;

    memset(sig, 0, sizeof(*sig));
    strncpy(sig->AppSignature, APP_SIG, sizeof(sig->AppSignature) - 1);
    strncpy(sig->DllSignature, DLL_SIG, sizeof(sig->DllSignature) - 1);
    return 0;
}

__declspec(dllexport) int NP_GetData(TRACKIRDATA *d)
{
    static int calls = 0;
    float yaw, pitch, roll, x, y, z;
    if (calls++ < 3) logline("NP_GetData llama %d", calls);

    if (!d) return 0;

    ensure_map();

    memset(d, 0, sizeof(*d));

    if (g_view == NULL)
        return 2; /* NP_ERR_DEVICE_NOT_PRESENT */

    read_pose(&yaw, &pitch, &roll, &x, &y, &z);

    /* Filtro exponencial con constante de tiempo + zona muerta por eje. */
    {
        float raw[6];
        unsigned long long now = GetTickCount64();
        double dt = 0.016;

        raw[0] = yaw; raw[1] = pitch; raw[2] = roll; raw[3] = x; raw[4] = y; raw[5] = z;

        if (g_filt_init && now > g_filt_tick)
        {
            dt = (double)(now - g_filt_tick) / 1000.0;
            if (dt > 0.25) dt = 0.25;
        }

        double alpha = 1.0 - exp(-dt / (g_smooth_ms / 1000.0));

        if (!g_filt_init)
        {
            for (int i = 0; i < 6; i++) g_f[i] = raw[i];
            g_filt_init = 1;
        }
        else
        {
            for (int i = 0; i < 6; i++)
            {
                float dead = i < 3 ? g_dead_rot : g_dead_pos;
                float diff = raw[i] - g_f[i];

                if (diff > dead || diff < -dead)
                    g_f[i] += (float)(diff * alpha);
            }
        }

        g_filt_tick = now;

        yaw = g_f[0]; pitch = g_f[1]; roll = g_f[2];
        x = g_f[3]; y = g_f[4]; z = g_f[5];
    }

    /* TrackIR: +yaw = girar a la izquierda, +X = izquierda, +Y = arriba.
       Las rotaciones se envian con el signo de la regla de la mano derecha
       (el juego las niega). */
    d->Status = 0;
    d->FrameSignature = next_frame();
    d->IOData = 0;
    d->Yaw = -clampf(yaw, -180.0f, 180.0f) / NP_MAX_ROTATION * NP_MAX_VALUE * g_sign[0];
    d->Pitch = -clampf(pitch, -180.0f, 180.0f) / NP_MAX_ROTATION * NP_MAX_VALUE * g_sign[1];
    d->Roll = -clampf(roll, -180.0f, 180.0f) / NP_MAX_ROTATION * NP_MAX_VALUE * g_sign[2];
    d->X = -clampf(x, -50.0f, 50.0f) / NP_MAX_TRANSLATION * NP_MAX_VALUE * g_sign[3];
    d->Y = clampf(y, -50.0f, 50.0f) / NP_MAX_TRANSLATION * NP_MAX_VALUE * g_sign[4];
    d->Z = -clampf(z, -50.0f, 50.0f) / NP_MAX_TRANSLATION * NP_MAX_VALUE * g_sign[5];

    return 0;
}

__declspec(dllexport) int NP_GetDataEX(TRACKIRDATA *d, void *appkey)
{
    (void)appkey;
    return NP_GetData(d);
}

__declspec(dllexport) int NP_StartDataTransmission(void)
{
    logline("NP_StartDataTransmission");
    g_started = 1;
    return 0;
}

__declspec(dllexport) int NP_StopDataTransmission(void)
{
    logline("NP_StopDataTransmission");
    g_started = 0;
    return 0;
}

__declspec(dllexport) int NP_StartCursor(void) { logline("NP_StartCursor"); return 0; }
__declspec(dllexport) int NP_StopCursor(void) { logline("NP_StopCursor"); return 0; }
__declspec(dllexport) int NP_ReCenter(void) { logline("NP_ReCenter"); return 0; }
