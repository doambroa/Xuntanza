# Xuntanza

Junta varias fuentes de sonido de Windows (tu micro, apps concretas como Spotify u OBS,
o todo lo que suena en un dispositivo) en **un único micrófono** que puedes elegir en Discord,
OBS o cualquier programa. Se maneja con cables: arrastras desde el punto de una fuente hasta
el nodo **Micro virtual** y listo.

## Cómo funciona

- **Captura por aplicación** con la API de *process loopback* de Windows (Windows 10 2004+ / 11):
  solo coge el sonido de esa app (y sus procesos hijos), y se reengancha sola si la cierras y la abres.
- **Micrófonos** y **"todo lo que suena en…"** (loopback de un dispositivo de salida) vía WASAPI.
- Mezcla interna a 48 kHz estéreo float, con volumen/silencio por fuente, vúmetros y limitador suave.
- La mezcla sale por **VB-CABLE** (driver gratuito de VB-Audio): Xuntanza escribe en «CABLE Input» y
  Discord escucha «CABLE Output». Es el único paso manual (Windows exige un driver firmado para crear un micro).
- Se guarda todo en `%APPDATA%\Xuntanza\grafo.json` y vive en la bandeja del sistema.

## Instalación

1. Instala [VB-CABLE](https://vb-audio.com/Cable/) (clic derecho en `VBCABLE_Setup_x64.exe` → Ejecutar como administrador → Install Driver) y reinicia.
2. Ejecuta `Xuntanza.exe` → *Instalar* (por usuario, sin admin; se desinstala desde Windows con su propio asistente).
3. En Discord: *Ajustes → Voz y vídeo → Dispositivo de entrada: CABLE Output*. Desactiva supresión de ruido y cancelación de eco.

## Compilar

```
dotnet publish -c Release -o out
```

(.NET 8, WPF, NAudio.) Dominio público (Unlicense).
