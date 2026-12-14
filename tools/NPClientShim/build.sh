# Compilación de las DLL del puente NPClient / TrackIR
#
# Se generan dos DLL con el mismo código fuente:
#   NPClient64.dll  (x86_64) -> juegos de 64 bits
#   NPClient.dll    (x86)    -> juegos de 32 bits
#
# Requiere MSYS2 con las cadenas ucrt64 y mingw32 (gcc).
# Ejemplo desde la carpeta _tools (donde se compiló originalmente):

# --- 64 bits ---
# export MSYSTEM=UCRT64; export PATH=/ucrt64/bin:/usr/bin:$PATH
# gcc -shared -O2 -o NPClient64.dll npclient_shim.c -static-libgcc -lm

# --- 32 bits ---
# export MSYSTEM=MINGW32; export PATH=/mingw32/bin:/usr/bin:$PATH
# gcc -shared -O2 -fno-use-linker-plugin -o NPClient.dll npclient_shim.c -static-libgcc

# Notas
#  - Las firmas (NP_GetSignature) van con DllSignature primero y AppSignature
#    después, y con los saltos de línea/espacios exactos que espera el juego.
#  - El registro apunta a la CARPETA (con barra final) que contiene las DLL:
#      HKCU\Software\NaturalPoint\NATURALPOINT\NPClient Location\Path
#      HKLM\Software\NaturalPoint\NATURALPOINT\NPClient Location\Path
#      HKLM\Software\WOW6432Node\NaturalPoint\NATURALPOINT\NPClient Location\Path
#  - npclient_shim.ini (junto a las DLL) permite ajustar signos, suavizado y
#    zona muerta sin recompilar.
