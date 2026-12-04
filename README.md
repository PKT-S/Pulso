# Pulso

Monitor de rendimiento para jugar: frametimes, 1% / 0,1% low, cuello de botella, temperaturas, ping al servidor
del juego y a internet por separado, y el porqué de cada tirón. Graba cada sesión para analizarla después (horas por juego, calendario,
rendimiento por juego y driver, repetición de sesiones). Todo en un widget nativo: sin web ni puertos abiertos.

```
agent/Pulso.Agent   Agente .NET 10: sensores (LibreHardwareMonitor + NVML), frames (PresentMon), red, SQLite
agent/Pulso.Widget  Widget nativo (WPF): en vivo, sesiones y análisis
scripts/            build, instalación, arranque y autoarranque
```

## Requisitos

- **Windows 10 u 11 de 64 bits.**
- Para compilarlo: **SDK de .NET 10**.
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

**Smart App Control** (Seguridad de Windows › Control de aplicaciones y navegador): Pulso no va firmado, y Smart App
Control juzga cada `.exe` y `.dll` sin firma por su reputación en la nube de Microsoft. Un archivo que solo existe en tu
PC puede pasar unos días y bloquearse después (por ejemplo, tras reiniciar), sin haber cambiado. Recompilar no lo
arregla: el archivo nuevo pasa una o dos veces y vuelve a bloquearse. Por eso:

- El acceso del menú Inicio abre el widget con dos programas de Windows firmados por Microsoft:
  `conhost.exe --headless` (oculta la consola) y `dotnet.exe`, que ejecuta `Pulso.Widget.dll`. El `.exe` del widget ya
  no hace falta para abrirlo.
- El agente sigue siendo `Pulso.Agent.exe` (el widget comprueba que habla con él). Si un día Smart App Control lo
  bloquea, verás su aviso al arrancar Pulso.
- Las únicas soluciones definitivas son firmar Pulso con un certificado de confianza pública o desactivar Smart App
  Control. Smart App Control no admite excepciones por programa.

Para ver qué ha bloqueado: Visor de eventos › Registros de aplicaciones y servicios › Microsoft › Windows ›
CodeIntegrity › Operational, eventos 3077 y 3033.

## Instalación

Pulso aún no tiene instalador: se compila en tu PC y se instala con dos scripts. Son unos minutos y solo hay que
hacerlo una vez (y otra cada vez que quieras actualizar).

1. **Instala el SDK de .NET 10** (trae también los runtimes). Desde una terminal:

   ```
   winget install Microsoft.DotNet.SDK.10
   ```

   o descárgalo de [dotnet.microsoft.com](https://dotnet.microsoft.com/download/dotnet/10.0).

2. **Descarga Pulso**: en GitHub, *Code › Download ZIP* y descomprímelo, o con git:

   ```
   git clone https://github.com/PKT-S/Pulso.git
   ```

3. *(Opcional)* **Instala [PawnIO](https://pawnio.eu)** si quieres ver la temperatura y el consumo de la CPU y los
   ventiladores de la placa.

4. **Compílalo**: doble clic en `scripts\build.cmd`. La primera vez descarga PresentMon 2.6.0 desde el GitHub de
   Intel y comprueba su SHA-256 y su firma. Al final pasa los tests; si alguno falla, se para y no hay que instalar.

5. **Instálalo**: doble clic en `scripts\install.cmd` y acepta el permiso de administrador. Copia Pulso a
   `C:\Program Files\Pulso` y crea **Pulso** en el menú Inicio.

6. **Ábrelo**: busca **Pulso** en el menú Inicio. Windows pide permiso de administrador para el agente
   (`Pulso.Agent.exe`, editor desconocido); hace falta para leer temperaturas y el ping del servidor del juego. La
   primera vez el widget te enseña lo básico.

7. *(Opcional)* **Que arranque solo** al entrar en Windows: doble clic en `scripts\autostart.cmd`.

A partir de ahí no hay que hacer nada más: cuando abres un juego a pantalla completa, Pulso empieza a grabar la sesión.

**Actualizar**: descarga la versión nueva (o `git pull`) y repite los pasos 4 y 5. El instalador cierra Pulso antes
de copiar, y tus sesiones grabadas se conservan.

**Desinstalar**: doble clic en `scripts\uninstall.cmd`. Quita Pulso, su acceso y la tarea de inicio. Tus sesiones
siguen en `%ProgramData%\Pulso`; borra esa carpeta si también quieres quitarlas.

**Si algo falla:**

- *«La ejecución de scripts está deshabilitada»*: usa los `.cmd`, no los `.ps1`.
- *Windows pide instalar .NET al abrir Pulso*: falta el runtime; instala el SDK (paso 1) o el runtime que te ofrece.
- *Smart App Control bloquea Pulso*: ver la sección de arriba.
- *El widget no enseña datos*: el agente no está en marcha. Pulsa *Arrancar Pulso* en el widget y acepta el permiso
  de administrador.

## Usarlo

Doble clic (o desde la terminal) en `scripts\`:

```
build.cmd         compila el agente y el widget en dist\build y pasa los tests (si uno falla, se para)
test.cmd          pasa los tests contra lo compilado en dist\build
install.cmd       lo instala o actualiza en C:\Program Files\Pulso (pide administrador)
start-pulso.cmd   abre el widget, que arranca el agente como administrador
autostart.cmd     arrancarlo al entrar en Windows (tarea programada)
uninstall.cmd     quita la tarea, el agente y Program Files\Pulso (tus sesiones se quedan)
```

Después de instalarlo, **Pulso aparece en el menú Inicio**: abre el widget y, si el agente no está en marcha, lo
arranca (Windows pide permiso de administrador para `Pulso.Agent.exe`). El acceso abre el widget a través de
`dotnet.exe` (ver *Smart App Control* arriba); `start-pulso.cmd` lo abre igual.

**Widget** (`Pulso.Widget.dll`): ventana nativa sin bordes, translúcida y siempre encima, que no quita el foco al
juego ni sale en Alt+Tab. Se adapta a su forma (barra, apaisada, normal, vertical). Arrástrala, cambia su tamaño
desde cualquier borde, doble clic le hace llenar la pantalla (otro lo devuelve a su sitio) y clic derecho da *Análisis*, opacidad, fijar posición y
cerrar. En la vista completa, el engranaje junto a *En vivo* y *Análisis* abre *Ajustes*: dónde colocarlo eligiendo con
iconos (mitades, cuartos, tercios, toda la pantalla o su tamaño en una esquina, en cualquiera de tus pantallas), la
ventana, los avisos en partida (con límites de temperatura a mano), lo que hace durante la partida (dejar pasar los
clics al juego, los resúmenes), los ventiladores y dónde se guarda todo. En una mitad, o en un tercio pegado al borde,
se queda ese trozo de pantalla como la barra de tareas: las ventanas maximizadas ocupan el resto. Recuerda posición y tamaño en `%LOCALAPPDATA%\Pulso\widget.json`. Siempre corre como usuario normal.

- Se graba solo: un juego que lleva 15 s en primer plano a pantalla completa (o listado en
  `%LOCALAPPDATA%\Pulso\games.txt`) abre una sesión; termina cuando cierras el juego. Menos de 2 min se descarta.
- Datos: `%ProgramData%\Pulso\pulso.db` (SQLite) y `agent.log`, legibles solo por administradores.
  Sin administrador (desarrollo) van a `%LOCALAPPDATA%\Pulso`. La primera vez copia la base de datos antigua.
- Como administrador lee además la temperatura y el consumo de la CPU (driver PawnIO) y detecta el servidor de
  juegos UDP (ETW). Sin administrador esos valores salen como "—".
- **Red**: la tarjeta separa el ping al **servidor del juego** (línea continua) del ping a **internet** (1.1.1.1, línea
  discontinua), cada uno con su jitter y su pérdida. Si el servidor sube y tu internet va bien, es el servidor: sale
  el aviso *El servidor va a tirones* y la sesión lo marca en su gráfica de ping. Si suben los dos, es tu conexión
  (aviso *Tu conexión va lenta*). El servidor solo aparece con un juego abierto; si no responde al ping, lo dice y
  enseña solo internet. Los dos avisos se activan o quitan en *Ajustes*. Las sesiones grabadas antes de esta versión
  tienen una sola línea de ping.

## Seguridad

El agente corre como administrador, así que no debe poder usarse como puerta de entrada:

- **Solo se ejecuta como administrador desde Program Files**, donde los usuarios normales no pueden escribir: nadie
  puede cambiar su exe, sus DLL ni PresentMon por los suyos. Desde otra carpeta se niega a arrancar elevado.
- **Solo escribe en `%ProgramData%\Pulso`**, una carpeta suya con permisos solo para SYSTEM y Administradores. Si
  alguien la crea antes (o pone un enlace), la aparta y crea la suya. Nunca escribe en carpetas de usuario.
- **PresentMon** se comprueba (SHA-256 y firma de Intel) al instalar, y el agente vuelve a comprobar el hash antes de
  cada arranque.
- **Sin red ni web**: el agente no abre ningún puerto. El widget le habla por una tubería con nombre de Windows
  (`\\.\pipe\Pulso.Agent`) que solo admite a tu usuario y a los administradores, nunca desde la red ni desde apps
  aisladas (navegadores incluidos). Solo un administrador puede crear otra instancia de la tubería, y el widget
  comprueba que al otro lado está `Pulso.Agent.exe` de su propia carpeta antes de enviar nada. Máximo 8 conexiones
  en vivo; ninguna función ejecuta comandos ni escribe archivos.
- **El acceso del menú Inicio** está en la carpeta de todos los usuarios (solo administradores la cambian) y apunta a
  `conhost.exe` y `dotnet.exe` de las carpetas del sistema. El instalador comprueba que los dos tienen una firma válida
  de Microsoft antes de crearlo.
- **Dependencias**: versiones exactas con al menos 14 días, archivo de bloqueo, auditoría y firmas verificadas
  (`dotnet list package --vulnerable`, `dotnet nuget verify`).

Si Windows dice que "la ejecución de scripts está deshabilitada", usa los `.cmd` (saltan esa restricción solo para
ese script, sin cambiar la política del sistema).

## Desarrollo

```powershell
cd agent; dotnet run --project Pulso.Agent -- --track MiJuego.exe --min-minutes 0.5   # forzar un proceso
```

Diagnóstico (solo con `--debug`, por la tubería): `/api/debug/presenters` (qué procesos presentan frames) y
`/api/debug/sensors`. `PULSO_WIDGET_DEMO=full` abre el widget con datos de ejemplo, sin agente.

Dependencias fijadas a versiones exactas con al menos 14 días (`packages.lock.json`);
PresentMon 2.6.0 se descarga con verificación SHA-256 (`scripts/get-presentmon.ps1`).

## Licencia

Pulso se distribuye bajo la **GNU General Public License v3.0** (ver [`LICENSE`](LICENSE)): puedes usarlo, estudiarlo,
cambiarlo y compartirlo; si distribuyes una versión modificada, tiene que ser también GPL-3.0 y con su código.

Incluye o descarga software de terceros con sus propias licencias:

- [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) — MPL 2.0
- [PresentMon](https://github.com/GameTechDev/PresentMon) (Intel) — MIT; se descarga al compilar, no está en el repositorio
- Fuentes [JetBrains Mono](https://github.com/JetBrains/JetBrainsMono) y [Public Sans](https://github.com/uswds/public-sans)
  — SIL Open Font License 1.1 (`agent/Pulso.Widget/Fonts/`)
- Los paquetes de NuGet listados en `packages.lock.json`, cada uno con la suya.
