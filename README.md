# Pulso

Monitor de rendimiento para jugar: frametimes, 1% / 0,1% low, cuello de botella, temperaturas, ping al servidor
del juego y el porqué de cada tirón. Graba cada sesión para analizarla después (horas por juego, calendario,
rendimiento por juego y driver, repetición de sesiones).

```
agent/Pulso.Agent   Agente .NET 10: sensores (LibreHardwareMonitor + NVML), frames (PresentMon), red, SQLite, API
agent/Pulso.Widget  Widget nativo (WPF) siempre encima
web/                Dashboard: React 19 + Vite + Tailwind + Motion + uPlot + ECharts
scripts/            build, arranque y autoarranque
```

## Requisitos

- **Windows 10 u 11 de 64 bits.**
- Para compilarlo: **SDK de .NET 10** y **Node.js 22 o superior** (con npm).
- Para usarlo: los runtimes **.NET Desktop Runtime 10** y **ASP.NET Core Runtime 10** (vienen con el SDK; en un
  PC sin el SDK, Windows ofrece descargarlos la primera vez que se abre).
- Opcional, **[PawnIO](https://pawnio.eu)**: el driver con el que el agente lee la temperatura y el consumo de la CPU
  y los ventiladores y la bomba de la placa base. Sin él esos datos salen como "—"; todo lo demás funciona.

Funciona mejor con:

- **GPU NVIDIA**: el límite de consumo, qué frena la GPU, su reloj máximo y la versión del driver salen de NVML
  (viene con el driver de NVIDIA). Con AMD o Intel se ven la temperatura, la carga, el reloj y la VRAM, pero no eso.
- **Ryzen X3D de dos CCD** (7900X3D, 7950X3D, 9900X3D, 9950X3D): el análisis de qué CCD usa el juego y si está en el
  de V-Cache. En otras CPU esa parte no aparece.
- Los nombres de los ventiladores dependen de la placa: Pulso elige solo cuál es el de la CPU, y en el menú del
  widget (clic derecho › *Ventiladores de la CPU*) se puede escoger otro.

**Smart App Control**: Pulso no va firmado, así que si Smart App Control está activado (Seguridad de Windows ›
Control de aplicaciones y navegador) puede bloquear lo que compiles. Suele estar desactivado salvo en instalaciones
nuevas de Windows 11.

## Usarlo

Doble clic (o desde la terminal) en `scripts\`:

```
build.cmd         compila el dashboard y el agente en dist\build
install.cmd       lo instala o actualiza en C:\Program Files\Pulso (pide administrador)
start-pulso.cmd   arranca el agente como administrador y abre http://127.0.0.1:7461
autostart.cmd     arrancarlo al entrar en Windows (tarea programada)
uninstall.cmd     quita la tarea, el agente y Program Files\Pulso (tus sesiones se quedan)
```

Después de instalarlo, **Pulso aparece en el menú Inicio**: abre el widget y, si el agente no está en marcha, lo
arranca (Windows pide permiso de administrador).

En Edge o Chrome: menú › Aplicaciones › *Instalar Pulso* para abrirlo en su propia ventana.

**Widget** (botón *Widget* del dashboard, o `Pulso.Widget.exe`): ventana nativa sin bordes, translúcida y siempre
encima, que no quita el foco al juego ni sale en Alt+Tab. Se adapta a su forma (barra, apaisada, normal, vertical).
Arrástrala, cambia su tamaño desde cualquier borde, doble clic abre el dashboard y clic derecho da opacidad, fijar
posición y cerrar. Recuerda posición y tamaño en `%LOCALAPPDATA%\Pulso\widget.json`. Siempre corre como usuario
normal (el agente la abre a través de explorer.exe).

- Se graba solo: un juego que lleva 15 s en primer plano a pantalla completa (o listado en
  `%LOCALAPPDATA%\Pulso\games.txt`) abre una sesión; termina cuando cierras el juego. Menos de 2 min se descarta.
- Datos: `%ProgramData%\Pulso\pulso.db` (SQLite) y `agent.log`, legibles solo por administradores.
  Sin administrador (desarrollo) van a `%LOCALAPPDATA%\Pulso`. La primera vez copia la base de datos antigua.
- Como administrador lee además la temperatura y el consumo de la CPU (driver PawnIO) y detecta el servidor de
  juegos UDP (ETW). Sin administrador esos valores salen como "—".

## Seguridad

El agente corre como administrador, así que no debe poder usarse como puerta de entrada:

- **Solo se ejecuta como administrador desde Program Files**, donde los usuarios normales no pueden escribir: nadie
  puede cambiar su exe, sus DLL ni PresentMon por los suyos. Desde otra carpeta se niega a arrancar elevado.
- **Solo escribe en `%ProgramData%\Pulso`**, una carpeta suya con permisos solo para SYSTEM y Administradores. Si
  alguien la crea antes (o pone un enlace), la aparta y crea la suya. Nunca escribe en carpetas de usuario.
- **PresentMon** se comprueba (SHA-256 y firma de Intel) al instalar, y el agente vuelve a comprobar el hash antes de
  cada arranque.
- **Red**: solo `127.0.0.1:7461`; rechaza otras webs (Origin) y DNS rebinding (Host); CSP estricta (solo sus propios
  scripts, sin iframes); máximo 8 conexiones en vivo; sin ninguna función que ejecute comandos o escriba archivos.
- **Dependencias**: versiones exactas con al menos 14 días, archivos de bloqueo, `ignore-scripts`, auditoría y firmas
  verificadas (`npm audit`, `npm audit signatures`, `dotnet list package --vulnerable`, `dotnet nuget verify`).

Si Windows dice que "la ejecución de scripts está deshabilitada", usa los `.cmd` (saltan esa restricción solo para
ese script, sin cambiar la política del sistema).

## Desarrollo

```powershell
cd agent; dotnet run --project Pulso.Agent -- --track MiJuego.exe --min-minutes 0.5   # forzar un proceso
cd web;   npm run dev                                                                # :5173, proxy al agente
```

Sin agente, el dashboard usa datos de ejemplo (aviso "Sin agente · datos de ejemplo").
Diagnóstico (solo con `--debug`): `/api/debug/presenters` (qué procesos presentan frames) y `/api/debug/sensors`.

Dependencias fijadas a versiones exactas con al menos 14 días (`web/.npmrc`, `packages.lock.json`);
PresentMon 2.6.0 se descarga con verificación SHA-256 (`scripts/get-presentmon.ps1`).

## Licencia

Pulso se distribuye bajo la **GNU General Public License v3.0** (ver [`LICENSE`](LICENSE)): puedes usarlo, estudiarlo,
cambiarlo y compartirlo; si distribuyes una versión modificada, tiene que ser también GPL-3.0 y con su código.

Incluye o descarga software de terceros con sus propias licencias:

- [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) — MPL 2.0
- [PresentMon](https://github.com/GameTechDev/PresentMon) (Intel) — MIT; se descarga al compilar, no está en el repositorio
- Fuentes [JetBrains Mono](https://github.com/JetBrains/JetBrainsMono) y [Public Sans](https://github.com/uswds/public-sans)
  — SIL Open Font License 1.1 (`agent/Pulso.Widget/Fonts/`)
- Los paquetes de NuGet y npm listados en `packages.lock.json` y `web/package-lock.json`, cada uno con la suya.
