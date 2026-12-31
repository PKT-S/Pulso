# Pulso

![Pulso en vivo con Destiny 2: frametime, cuello de botella, red, GPU, CPU, memoria y disco](docs/captura-widget.png)

Monitor de rendimiento para jugar: frametimes, 1% / 0,1% low, cuello de botella, temperaturas, ping al servidor
del juego y a internet por separado, y el porqué de cada tirón. Graba cada sesión para analizarla después (horas por juego, calendario,
rendimiento por juego y driver, repetición de sesiones). Todo en un widget nativo: sin web ni puertos abiertos.

```
agent/Pulso.Agent   Agente .NET 10: sensores (LibreHardwareMonitor + NVML), frames (PresentMon), red, SQLite
agent/Pulso.Widget  Widget nativo (WPF): en vivo, sesiones y análisis
scripts/            build, instalación, arranque y autoarranque
```

## Descargar (lo más fácil)

**[Descargar Pulso para Windows x64](https://github.com/PKT-S/Pulso/releases/latest/download/Pulso-win-x64.zip)**
(la última versión), o elige una en [Releases](https://github.com/PKT-S/Pulso/releases).

1. **Descomprime el ZIP** donde quieras (clic derecho › *Extraer todo…*). No lo abras desde dentro del ZIP: Windows
   solo saca el archivo que pulsas y faltarían los demás.
2. **Doble clic en `Instalar Pulso.cmd`.** Viene ya compilado y con sus pruebas pasadas antes de publicarse: no hace
   falta el SDK de .NET ni compilar nada.
   - Si faltan **.NET Desktop Runtime 10** y **ASP.NET Core Runtime 10** (unos 100 MB), pregunta si los instala con
     `winget` (paquetes oficiales de Microsoft; Windows pide permiso).
   - El resto es igual que en [*Instalación*](#instalación): ofrece PawnIO (opcional), pregunta si quieres el
     autoarranque, pide permiso de administrador solo para copiarlo a `C:\Program Files\Pulso` y lo abre.

*(Opcional)* **Comprobar que el ZIP salió de este repositorio**: cada release lleva una atestación de origen firmada
por GitHub Actions. Con [GitHub CLI](https://cli.github.com):

```
gh attestation verify Pulso-win-x64.zip --repo PKT-S/Pulso
```

`SHA256SUMS.txt` solo comprueba que la descarga llegó entera: viene del mismo sitio que el ZIP, así que no prueba su
origen.

**Smart App Control**: Pulso no va firmado. El ZIP es igual para todos y su reputación en la nube de Microsoft crece
con cada descarga, pero en un PC con Smart App Control activado `Pulso.Agent.exe` puede bloquearse igual que uno
compilado en casa (ver [*Smart App Control*](#requisitos) más abajo).

**Actualizar**: cuando sale una versión nueva, el widget te avisa con un botón *Actualizar*. Un clic: Pulso la
descarga, comprueba su firma, se cierra unos segundos y vuelve ya actualizado, sin pedir permiso (tus sesiones y
ajustes se conservan). La tarjeta del aviso dice qué trae la versión nueva. Si la nueva no arranca en tu PC, Pulso
vuelve solo a la que tenías y te lo dice; *Ajustes* enseña tu versión y cómo acabó la última actualización. Si vienes de la v1.1.0 o anterior, esta vez el botón es *Descargar*: descarga el ZIP y vuelve a
abrir `Instalar Pulso.cmd`, y desde ahí ya se actualiza solo. El aviso se puede quitar en *Ajustes*.
**Desinstalar**: `scripts\uninstall.cmd`, dentro de la carpeta descomprimida.

Cada versión la compila GitHub Actions a partir de una etiqueta (`.github/workflows/release.yml`): todo el mundo
descarga los mismos archivos. Para publicar una, un mantenedor ejecuta `git tag v1.0.0` y `git push origin v1.0.0`.
Solo `vX.Y.Z` sale como versión normal; cualquier otra (`v1.0.0-beta`, `v1.3.0.rc1`) sale como *pre-release*, y el
enlace de descarga directa sigue dando la `vX.Y.Z` más alta.

Si GitHub Actions no está disponible, la misma release se compila y publica desde un PC con
`scripts\release-local.ps1`. Los dos caminos, paso a paso, están en [`docs/publicar-release.md`](docs/publicar-release.md).

## Cómo funciona

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/arquitectura-dark.png">
  <img alt="Arquitectura de Pulso: el juego presenta frames que PresentMon pasa al agente (administrador, en Program Files); el agente lee los sensores, hace ping al servidor del juego y a internet, graba las sesiones en pulso.db y las sirve por una tubería con nombre al widget, que corre como usuario normal" src="docs/arquitectura-light.png">
</picture>

- **El agente** (`Pulso.Agent`) corre como administrador y solo desde `C:\Program Files\Pulso`. Arranca PresentMon
  (tras comprobar su SHA-256) para tener el tiempo de cada frame, lee los sensores, hace ping al servidor del juego y
  a internet cada segundo, y graba cada sesión en `%ProgramData%\Pulso\pulso.db`.
- **El widget** (`Pulso.Widget`) corre como tu usuario. Habla con el agente por la tubería `\\.\pipe\Pulso.Agent`
  (sin puertos de red) y comprueba que al otro lado está de verdad `Pulso.Agent.exe`. Si el agente no está en marcha,
  lo arranca con el permiso de Windows.

Versión interactiva, con cada pieza enlazada a su código: descarga
[`docs/arquitectura.html`](docs/arquitectura.html) y ábrela en el navegador. Hecha con
[Archify](https://github.com/tt-a1i/archify) a partir de [`docs/arquitectura.json`](docs/arquitectura.json).

## Requisitos

- **Windows 10 u 11 de 64 bits.**
- Para compilarlo: **SDK de .NET 10** (`install.cmd` lo instala si falta).
- Para usarlo: los runtimes **.NET Desktop Runtime 10** y **ASP.NET Core Runtime 10** (vienen con el SDK; en un
  PC sin el SDK, Windows ofrece descargarlos la primera vez que se abre).
- Opcional, **[PawnIO](https://pawnio.eu)**: el driver con el que el agente lee la temperatura y el consumo de la CPU
  y los ventiladores y la bomba de la placa base. Sin él esos datos salen como "—"; todo lo demás funciona.

Funciona mejor con:

- **GPU NVIDIA**: el límite de consumo, qué frena la GPU, su reloj máximo y la versión del driver salen de NVML
  (viene con el driver de NVIDIA). Con AMD o Intel se ven la temperatura, la carga, el reloj y la VRAM, pero no eso.
- **Varias gráficas**: Pulso mira la dedicada con más memoria, no la integrada del procesador. Para elegir otra
  está `gpu.txt` (*Elegir la gráfica*, más abajo).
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

1. **Descarga Pulso y descomprímelo**: en GitHub, *Code › Download ZIP*; luego clic derecho en el ZIP › *Extraer
   todo…* (o `git clone https://github.com/PKT-S/Pulso.git`). No lo abras desde dentro del ZIP: Windows solo saca el
   archivo que pulsas y faltarían los demás.
2. **Doble clic en `scripts\install.cmd`.** Hace todo solo y te pregunta lo justo:
   - Si falta **.NET 10**, pregunta si lo instala. Usa `winget` con el paquete oficial de Microsoft, y Windows pide
     permiso. Sin `winget`, abre la página de descarga.
   - Si no tienes **PawnIO**, pregunta si lo instala (opcional, versión 2.2.0 con `winget`). Es el driver con el
     que Pulso lee la temperatura, el reloj y el consumo de la CPU y los ventiladores de la placa; sin él salen como
     «—» y la tarjeta de CPU te lo dice.
   - **Compila Pulso y pasa sus pruebas** con tu usuario. La primera vez tarda unos minutos y descarga PresentMon
     2.6.0 desde el GitHub de Intel, comprobando su SHA-256 y su firma. Si una prueba falla, se para sin instalar.
   - Pregunta si quieres que **grabe tus partidas desde que entras en Windows** (una tarea programada, sin pedir
     permiso cada vez).
   - Pide permiso de administrador **solo para copiarlo** a `C:\Program Files\Pulso` y crear **Pulso** en el menú
     Inicio.
   - **Lo abre.** Si Windows pide permiso para `Pulso.Agent.exe` (editor desconocido), acéptalo: hace falta para leer
     temperaturas y el ping del servidor del juego. La primera vez, el widget te enseña lo básico.

Ábrelo con doble clic normal, no con *Ejecutar como administrador*. Pulso se compila con tu usuario y solo la copia
pide permiso.

A partir de ahí no hay que hacer nada más: cuando abres un juego a pantalla completa, Pulso empieza a grabar la sesión.

Si dijiste que no a PawnIO, puedes instalarlo luego desde [pawnio.eu](https://pawnio.eu) (o volver a abrir
`install.cmd`): el agente lo detecta solo en unos segundos, sin reiniciar nada.

**Actualizar**: descarga la versión nueva (o `git pull`) y vuelve a hacer doble clic en `install.cmd`. Solo recompila
si el código ha cambiado, cierra Pulso antes de copiar y conserva tus sesiones grabadas.

**Desinstalar**: doble clic en `scripts\uninstall.cmd`. Quita Pulso, su acceso y la tarea de inicio. Tus sesiones
siguen en `%ProgramData%\Pulso`; borra esa carpeta si también quieres quitarlas.

**Si algo falla:**

- *«La ejecución de scripts está deshabilitada»*: usa los `.cmd`, no los `.ps1`.
- *No se pudo instalar .NET 10*: instálalo a mano desde
  [dotnet.microsoft.com](https://dotnet.microsoft.com/download/dotnet/10.0) (el «SDK» para Windows x64) y vuelve a
  abrir `install.cmd`.
- *Smart App Control bloquea Pulso*: ver la sección de arriba.
- *El widget no enseña datos*: el agente no está en marcha. Pulsa *Arrancar Pulso* en el widget y acepta el permiso
  de administrador.
- *El widget se cierra solo*: los errores que no esperaba se guardan en `%LOCALAPPDATA%\Pulso\widget-errores.log`
  (pégalo en la barra de direcciones del Explorador). Mándalo con lo que hacías cuando se cerró: no lleva datos
  personales, solo qué falló y dónde.

## Usarlo

Doble clic (o desde la terminal) en `scripts\`:

```
build.cmd         compila el agente y el widget en dist\build y pasa los tests (si uno falla, se para)
test.cmd          pasa los tests contra lo compilado en dist\build
install.cmd       todo en uno: instala .NET 10 si falta, compila si hace falta, lo instala y lo abre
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
- **Elegir la gráfica** (solo si tienes varias y Pulso no mira la que quieres): crea
  `%LOCALAPPDATA%\Pulso\gpu.txt` con parte de su nombre en una línea (`RTX 4070`, `Arc A770`) y reinicia el agente.
  Con dos NVIDIA o AMD iguales, pon su identificador (`/gpu-nvidia/1`): `agent.log` los lista. Si ninguna
  coincide, elige Pulso. No pongas la integrada de AMD salvo que la necesites: en algún equipo, leerla cierra el agente.
- Datos: `%ProgramData%\Pulso\pulso.db` (SQLite) y `agent.log` (con el anterior, `agent.old.log`; 1 MB cada
  uno como mucho), legibles solo por administradores.
  Sin administrador (desarrollo) van a `%LOCALAPPDATA%\Pulso`. La primera vez copia la base de datos antigua.
- Como administrador lee además la temperatura y el consumo de la CPU (driver PawnIO) y detecta el servidor de
  juegos UDP (ETW). Sin administrador esos valores salen como "—".
- **Red**: la tarjeta separa el ping al **servidor del juego** (línea continua) del ping a **internet** (1.1.1.1, línea
  discontinua), cada uno con su jitter y su pérdida. Si el servidor sube y tu internet va bien, es el servidor: sale
  el aviso *El servidor va a tirones* y la sesión lo marca en su gráfica de ping. Si suben los dos, es tu conexión
  (aviso *Tu conexión va lenta*). El servidor solo aparece con un juego abierto; si no responde al ping, lo dice y
  enseña solo internet. Los dos avisos se activan o quitan en *Ajustes*. Las sesiones grabadas antes de esta versión
  tienen una sola línea de ping. Por Wi‑Fi, la tarjeta enseña también la señal y el canal, y cada lag dice si la señal
  bajó en ese momento.
- **Revisión del PC** (en *Análisis*): la frecuencia de cada pantalla, cómo va conectada la gráfica (PCIe x16 o x8, y
  su generación), Resizable BAR, el plan de energía, el Modo juego, la programación de GPU acelerada por hardware y la
  integridad de memoria. Solo lo lee: no cambia nada, y cada punto dice dónde se cambia.
- **Estabilidad**: lee del registro de eventos de Windows los reinicios del driver de la gráfica, los errores de
  hardware (WHEA), los apagados sin cerrar Windows y los cierres o cuelgues de tus juegos. Salen en *Análisis* y, si
  pasaron jugando, como primer aviso del diagnóstico de esa sesión.
- **¿Mejoró de verdad?**: tras un driver o un parche, la evolución de *Análisis* dice si el cambio en el 1% low es real
  o cabe en lo que varían tus sesiones de por sí (intervalo del 95 % con las sesiones de antes y de después).
- **Shaders**: si los tirones sin otra causa se juntan en los primeros minutos de cada partida, el diagnóstico lo
  dice, y si es la primera sesión tras un driver o un parche.
- **Notas**: cada sesión tiene una casilla para escribir una nota («ratón nuevo», «con amigos»), que sale también en
  la evolución de *Análisis*.
- **Tus pruebas** (en *Análisis*): compara las sesiones con y sin cada nota («sin Discord», «EXPO off») y con y sin
  cada superposición enganchada al juego (Discord, Steam, NVIDIA, RivaTuner, OBS…), dentro del mismo juego y con el
  mismo intervalo del 95 %. Las superposiciones las detecta el agente por las DLL que Windows carga en el juego, sin
  abrir el proceso del juego (los anticheats vigilan eso).
- **Qué te haría ganar más**: las causas de tus tirones ordenadas por tirones por hora, cada una con qué probar.
- **La gráfica de otros programas**: además de la CPU, cuánto usan Chrome, Discord y compañía la gráfica, de normal y
  en los tirones (si sube en ellos, la sesión sugiere quitar su aceleración por hardware).
- **Revisión del PC**, además: la grabación en segundo plano de Xbox, el tamaño de la caché de shaders de NVIDIA, los
  programas de RGB o de la placa en marcha (iCUE, MSI Center, Armoury Crate…) y el archivo de paginación.
- **Tu internet por horas** y **Consumo** (en *Análisis*): los tirones de red por hora de juego a cada hora del día, y
  los kWh de la gráfica y la CPU con lo que cuestan (el precio de la luz se pone en *Ajustes*).
- **Tus datos** (en *Ajustes*): el tamaño de la base de datos, una copia en `Documentos\Pulso\Copias` y aligerar las
  sesiones de hace más de 6 meses (se borra su detalle segundo a segundo; se quedan sus cifras, tirones y causas).

## Seguridad

El agente corre como administrador, así que no debe poder usarse como puerta de entrada:

- **Solo se ejecuta como administrador desde Program Files**, donde los usuarios normales no pueden escribir: nadie
  puede cambiar su exe, sus DLL ni PresentMon por los suyos. Desde otra carpeta se niega a arrancar elevado.
- **Solo escribe en `%ProgramData%\Pulso`**, una carpeta suya con permisos solo para SYSTEM y Administradores. Si
  alguien la crea antes (o pone un enlace), la aparta y crea la suya. Nunca escribe en carpetas de usuario: la copia
  de *Tus datos* la hace el agente dentro de esa carpeta, se la pasa al widget por la tubería (que solo abren tu
  usuario y los administradores) y la guarda el widget, como tu usuario. Copiar y aligerar piden la cabecera
  `X-Pulso`, como el resto de cambios, y no se hacen mientras se graba una partida.
- **PresentMon** se comprueba (SHA-256 y firma de Intel) al instalar, y el agente vuelve a comprobar el hash antes de
  cada arranque.
- **Sin red ni web**: el agente no abre ningún puerto. El widget le habla por una tubería con nombre de Windows
  (`\\.\pipe\Pulso.Agent`) que solo admite a tu usuario y a los administradores, nunca desde la red ni desde apps
  aisladas (navegadores incluidos). Solo un administrador puede crear otra instancia de la tubería, y el widget
  comprueba que al otro lado está `Pulso.Agent.exe` de su propia carpeta antes de enviar nada. Máximo 8 conexiones
  en vivo. La única función que descarga o ejecuta algo es *Actualizar* (abajo), y solo instala lo que lleva la firma
  del mantenedor.
- **El acceso del menú Inicio** está en la carpeta de todos los usuarios (solo administradores la cambian) y apunta a
  `conhost.exe` y `dotnet.exe` de las carpetas del sistema. El instalador comprueba que los dos tienen una firma válida
  de Microsoft antes de crearlo.
- **Aviso de versiones nuevas**: en las versiones descargadas de Releases, el widget pregunta dos veces al día a
  `api.github.com` cuál es la última. Solo lee el número de versión. GitHub ve tu IP, como al visitar la web; se apaga
  en *Ajustes*. Lo compilado desde el código no pregunta nunca.
- **Actualizar en un clic**: solo cuando pulsas *Actualizar*, el agente descarga de las Releases de este repositorio
  el ZIP y su firma (`Pulso-win-x64.zip.sig`) a `%ProgramData%\Pulso\update` (solo administradores) y comprueba la
  firma con la clave pública que lleva dentro (`agent/Pulso.Agent/Updates/ReleaseKey.cs`). La clave privada está solo
  en el PC del mantenedor, cifrada con contraseña, así que ni con la cuenta de GitHub, ni con los servidores de
  descarga ni con tu conexión se puede colar una actualización. Firma esa versión exacta: no acepta una versión
  anterior ni una beta. Si encaja, ejecuta el `install.ps1` de esa versión, que guarda una copia de la instalada y vuelve a
  ella si la copia falla o si el agente nuevo no responde a los 30 s. Lo que pasó queda en
  `%ProgramData%\Pulso\update\update.log`, y cómo acabó en `resultado.txt`, que el widget enseña en *Ajustes*.
- **Dependencias**: versiones exactas con al menos 14 días, archivo de bloqueo, auditoría y firmas verificadas
  (`dotnet list package --vulnerable`, `dotnet nuget verify`).

Si Windows dice que "la ejecución de scripts está deshabilitada", usa los `.cmd` (saltan esa restricción solo para
ese script, sin cambiar la política del sistema).

## Desarrollo

```powershell
cd agent; dotnet run --project Pulso.Agent -- --track MiJuego.exe --min-minutes 0.5   # forzar un proceso
dotnet run --project Pulso.Agent -- --gpu "RTX 4070"   # forzar una gráfica (manda sobre gpu.txt)
```

Diagnóstico (solo con `--debug`, por la tubería): `/api/debug/presenters` (qué procesos presentan frames) y
`/api/debug/sensors`. `PULSO_WIDGET_DEMO=full` abre el widget con datos de ejemplo, sin agente.

El diagrama de *Cómo funciona* sale de `docs/arquitectura.json`. Si cambia la arquitectura, edítalo (sus `sources`
apuntan a líneas de un commit concreto) y vuelve a generarlo con Archify:
`archify finalize architecture docs/arquitectura.json docs/arquitectura.html --repo-root . --quality showcase`. Las
imágenes `docs/arquitectura-*.png` son recortes de su captura en modo claro y oscuro.

Dependencias fijadas a versiones exactas con al menos 14 días (`packages.lock.json`);
PresentMon 2.6.0 se descarga con verificación SHA-256 (`scripts/get-presentmon.ps1`).

## Licencia

Pulso se distribuye bajo la **GNU General Public License v3.0** (ver [`LICENSE`](LICENSE)): puedes usarlo, estudiarlo,
cambiarlo y compartirlo; si distribuyes una versión modificada, tiene que ser también GPL-3.0 y con su código.

Incluye o descarga software de terceros con sus propias licencias:

- [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) — MPL 2.0
- [PresentMon](https://github.com/GameTechDev/PresentMon) (Intel) — MIT; se descarga al compilar, no está en el repositorio. El ZIP de las
  releases lo incluye, con su licencia en `licenses/PresentMon-LICENSE.txt`
- Fuentes [JetBrains Mono](https://github.com/JetBrains/JetBrainsMono) y [Public Sans](https://github.com/uswds/public-sans)
  — SIL Open Font License 1.1 (`agent/Pulso.Widget/Fonts/`)
- Los paquetes de NuGet listados en `packages.lock.json`, cada uno con la suya.
