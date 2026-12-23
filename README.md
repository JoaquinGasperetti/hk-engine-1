# HK Engine Studio

HK Engine es ahora una herramienta nativa para crear y probar escenas 3D de PC. El editor se ejecuta como aplicación Windows; el viewport usa DirectX 11, materiales PBR, cámara perspectiva, luces y mapa de sombras en tiempo real.

## Requisitos

- Windows 10/11 con DirectX 11.
- .NET SDK 10 o superior.
- Conexión a NuGet durante la primera restauración de paquetes.

## Abrir el editor

Desde la raíz del repositorio ejecutá:

```powershell
dotnet run --project desktop/HkEngine.Studio/HkEngine.Studio.csproj
```

También podés abrir `HKEngine.Studio.cmd`. El editor carga de inicio la plantilla `templates/fps_exploration`; **Archivo → Nuevo proyecto** crea un mapa 12×12 listo para editar y **Abrir proyecto** carga otra carpeta con `project.json` y `maps/*.json`.

## Crear y editar escenas

- Seleccioná mapas desde el panel **Mapas**. Las celdas `0` generan suelo y los valores `1–5` generan bloques de muro con materiales distintos.
- Agregá entidades desde **Escena → Añadir entidad**. El inspector permite cambiar tipo, nombre y posición en la grilla; **Eliminar** y **Guardar mapa** persisten los cambios en JSON.
- **Añadir luz puntual** crea una luz de escena y guarda su posición, color, alcance e intensidad en `lighting.pointLights`.
- **Importar modelo** carga modelos con Assimp, incluyendo OBJ, FBX, glTF/GLB, Collada y STL, y asigna el recurso a la entidad seleccionada.
- Arrastrá con el botón izquierdo para orbitar, usá la rueda para zoom y el botón derecho para paneo.
- **Probar** cambia a una cámara en primera persona. WASD mueve con colisión de grilla; flechas miran y Esc vuelve al editor.

La luz direccional proyecta sombras en tiempo real. El viewport limita las luces puntuales a siete además del ambiente y el sol para respetar el presupuesto de ocho luces del renderer. Las luces puntuales no proyectan sombras.

## Formato de proyecto

Se conserva la estructura de mapas JSON para facilitar la migración:

```text
mi_juego/
├── project.json
├── maps/
│   └── level_01.json
└── assets/
    └── models/
```

Un mapa contiene `grid`, `entities`, `spawn`, `atmosphere` y `lighting`. Las entidades pueden guardar un `model` relativo al proyecto, por ejemplo `assets/models/puerta.glb`.

## Crear el ejecutable

`desktop/build-release.cmd` publica un ejecutable Windows x64 autocontenido en `desktop/publish/win-x64/`:

```powershell
dotnet publish desktop/HkEngine.Studio/HkEngine.Studio.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o desktop/publish/win-x64
```

## Arquitectura actual

- `desktop/HkEngine.Studio/`: aplicación WPF, formato de proyecto, edición, viewport DirectX 11 y modo de prueba.
- `templates/`: proyectos iniciales y mapas JSON.

El runtime PS2, los exportadores Athena y el editor web se retiraron del repositorio. La lógica de juego programable y un empaquetador de juegos independiente del editor todavía no forman parte de esta versión.
