# HK Engine Studio

HK Engine es una herramienta nativa para crear y probar escenas 3D de PC. El editor se ejecuta como aplicación Windows; el viewport usa DirectX 11, materiales PBR, cámara perspectiva, luces y mapa de sombras en tiempo real.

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
- Agregá entidades desde **Escena → Añadir entidad**. El inspector permite cambiar nombre, tipo, posición en grilla (`X`, `Z`), altura (`Y`), rotación `Y`, escala, diálogo/nota y modelo 3D (importar o quitar).
- **Añadir luz puntual** crea una luz de escena y guarda su posición, color, alcance e intensidad en `lighting.pointLights`.
- El panel **Iluminación** expone color, intensidad, azimut, elevación, luz ambiente, multiplicador atmosférico (`lightMul`), resolución de sombras (`256–4096`) y sombras dinámicas del sol.
- **Importar modelo** carga modelos con Assimp (`OBJ`, `FBX`, `glTF/GLB`, `Collada`, `STL`) y asigna el recurso a la entidad seleccionada.
- Arrastrá con el botón izquierdo para orbitar, usá la rueda para zoom y el botón derecho para paneo. El gizmo de selección se sincroniza automáticamente con la cámara y distingue visualmente **Mover** (puntos), **Rotar** (anillo) y **Escalar** (cuadrados).
- **Probar** cambia a una cámara en primera persona. `WASD` mueve con colisión de grilla; flechas miran y `Esc` vuelve al editor (sin bloquear atajos del sistema como `Alt+F4`).

La luz direccional proyecta sombras en tiempo real. El viewport limita las luces puntuales a siete además del ambiente y el sol para respetar el presupuesto de ocho luces del renderer. Las luces puntuales no proyectan sombras.

## Formato de proyecto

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

`desktop/build-release.cmd` publica un ejecutable Windows x64 autocontenido en `desktop/publish/win-x64/` y copia las plantillas:

```powershell
dotnet publish desktop/HkEngine.Studio/HkEngine.Studio.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o desktop/publish/win-x64
```

## Arquitectura actual

- `desktop/HkEngine.Core/`: librería `net10.0` sin dependencias de UI (modelo JSON `ProjectModel`, constantes de escala `SceneMetrics`, validación hexadecimal `HexColorHelper` y colisiones `GridCollision`).
- `desktop/HkEngine.Studio/`: aplicación WPF, viewport DirectX 11, inspector, gizmos y modo de prueba.
- `templates/`: proyectos iniciales y mapas JSON (12×12).

La lógica de juego programable, las físicas rígidas, un Scene Graph / ECS desacoplado de la grilla y un empaquetador independiente del editor todavía no forman parte de esta versión.
