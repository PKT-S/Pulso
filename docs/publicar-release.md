# Publicar una release de Pulso

Guía para quien mantiene Pulso. Quien lo usa no compila nada: descarga `Pulso-win-x64.zip` de *Releases*, lo
descomprime y abre `Instalar Pulso.cmd`. Este documento explica cómo se genera ese ZIP.

Hay dos caminos y los dos dan el mismo ZIP:

- **A. Con GitHub Actions**: subes una etiqueta y GitHub lo compila, lo prueba y publica la release.
- **B. En local**: si Actions no está disponible, lo compilas y lo pruebas en tu PC con `scripts\release-local.ps1`.

## Antes de empezar (una sola vez)

En un PC con Windows 10/11 x64:

1. **Git** y la sesión de GitHub iniciada (el primer `git push` abre la ventana de Git Credential Manager).
2. **Solo para el camino B: el SDK de .NET 10** (unos 800 MB):
   `winget install Microsoft.DotNet.SDK.10 --architecture x64`
3. Un clon del repositorio con la rama principal al día: `git pull`.

PresentMon no se descarga a mano: `scripts\build.ps1` lo baja y comprueba su SHA-256 la primera vez.

## Elegir el número de versión

- `vX.Y.Z` (por ejemplo `v1.2.0`): versión normal. Si es la más alta, pasa a ser *latest* y es la que da el enlace
  de descarga directa del README.
- Cualquier otra (`v1.2.0-beta`, `v1.2.0.rc1`): *pre-release*. No cambia lo que descarga el enlace directo.

## A. Con GitHub Actions

```powershell
git tag v1.2.0
git push origin v1.2.0
```

En *Actions › Release* se ve el progreso. Si una prueba falla, no se publica nada: arregla, haz commit y usa una
etiqueta nueva. La release lleva el ZIP, `SHA256SUMS.txt` y una atestación de origen firmada por GitHub.

## B. En local, sin GitHub Actions

1. Crea y sube la etiqueta, y sitúate en ella (sin cambios sin confirmar):

   ```powershell
   git tag v1.2.0
   git push origin v1.2.0
   git checkout v1.2.0
   ```

   Si el workflow de Actions sigue activo, el `push` de la etiqueta ya publica la release: usa este camino solo
   cuando Actions no funcione.

2. Compila, pasa las pruebas y empaqueta:

   ```powershell
   powershell -ExecutionPolicy Bypass -File scripts\release-local.ps1 -Version v1.2.0
   ```

   Deja en `dist\` tres archivos: `Pulso-v1.2.0-win-x64.zip`, `Pulso-win-x64.zip` (el mismo, con nombre fijo para
   el enlace directo) y `SHA256SUMS.txt`. Si una prueba falla, se para antes de empaquetar.

3. Publica la release, de una de estas dos formas:

   - **Desde el script**: añade `-Publish`. Muestra el tipo de release (*latest*, normal o *pre-release*), pide
     confirmación y la crea con la API de GitHub usando el inicio de sesión de `git push` (o `$env:GITHUB_TOKEN`).
     La crea primero como borrador y solo la hace pública cuando están subidos los tres archivos.

     ```powershell
     powershell -ExecutionPolicy Bypass -File scripts\release-local.ps1 -Version v1.2.0 -Publish
     ```

   - **A mano, desde la web**: *Releases › Draft a new release*, elige la etiqueta, título `Pulso v1.2.0`,
     *Generate release notes*, adjunta los tres archivos de `dist\` y publica. Para una *pre-release* marca
     *Set as a pre-release*; si ya hay una versión más alta, desmarca *Set as the latest release*.

4. Vuelve a la rama principal: `git checkout main` (o la rama que uséis).

Una release hecha en local no lleva atestación de origen (solo GitHub Actions puede firmarla): para verificarla
queda `SHA256SUMS.txt`.

## Comprobar la release antes de anunciarla

1. Descarga el ZIP con el enlace directo, `https://github.com/<dueño>/<repo>/releases/latest/download/Pulso-win-x64.zip`,
   y compara su hash con `SHA256SUMS.txt`:

   ```powershell
   (Get-FileHash Pulso-win-x64.zip -Algorithm SHA256).Hash.ToLower()
   ```

2. En un PC o máquina virtual sin el SDK de .NET: descomprime, abre `Instalar Pulso.cmd` y comprueba que instala
   los runtimes, se copia a `C:\Program Files\Pulso` y abre el widget.

## Problemas frecuentes

| Mensaje | Qué hacer |
|---|---|
| `No existe la etiqueta vX.Y.Z` | `git tag vX.Y.Z` y `git push origin vX.Y.Z` |
| `La etiqueta vX.Y.Z no apunta al commit actual` | `git checkout vX.Y.Z` |
| `Hay cambios sin confirmar` | Haz commit o descártalos: el ZIP tiene que ser exactamente el commit de la etiqueta |
| `No .NET SDKs were found` | Instala el SDK de .NET 10 (ver *Antes de empezar*) |
| `Fallaron N tests` | No se publica nada. Arregla, haz commit y usa una etiqueta nueva |
| `Ya existe la release vX.Y.Z` | Ya está publicada (quizá por Actions). Bórrala en la web o usa otra versión |
| *Smart App Control* no deja ejecutar las pruebas | El script se para: una release nunca sale con pruebas sin ejecutar. Desactívalo en ese PC o usa el camino A |
