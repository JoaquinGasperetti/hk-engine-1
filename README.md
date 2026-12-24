# HK Engine

Motor en desarrollo para crear y probar juegos 3D de PC sobre una grilla. Incluye un editor (**HK Engine Studio**) y un reproductor independiente (**HK Engine Runtime**), ambos para Windows, con DirectX 11, materiales PBR, luces y sombras en tiempo real.

## Requisitos

- Windows 10/11 con DirectX 11.
- .NET SDK 10 o superior.
- Conexión a NuGet durante la primera restauración de paquetes.

## Abrir el editor

Desde la raíz del repositorio:

```powershell
dotnet run --project desktop/HkEngine.Studio/HkEngine.Studio.csproj
```

También podés abrir `HKEngine.Studio.cmd`. El editor carga de inicio la plantilla `templates/fps_exploration`. **Archivo → Nuevo proyecto** crea un mapa 12×12 y **Abrir proyecto** carga otro `project.json`.

Plantillas incluidas: `fps_exploration`, `horror_stealth` y `arcade_arena`.

## Editor

- **Mapas:** crear, duplicar y eliminar. Se puede regenerar la sala en 12×12, 16×16 o 24×24.
- **Blockout:** las herramientas *Pintar* y *Borrar* editan la grilla. La celda `0` es suelo y los valores `1–5` son muros con materiales distintos.
- **Entidades:** prop, NPC, enemigo, interruptor e ítem, con nombre, posición, altura, rotación, escala, diálogo y modelo 3D.
- **Portales:** una entidad con mapa destino carga ese mapa al interactuar.
- **Patrullas:** distancia y velocidad configurables para enemigos.
- **Materiales:** color, albedo, normal, roughness y repetición UV para el suelo y cada tipo de muro.
- **Iluminación y atmósfera:** sol, luz ambiente, luces puntuales, resolución de sombras, color de fondo/niebla y audio ambiente en bucle.
- **Modelos:** importa `OBJ`, `FBX`, `glTF/GLB`, `Collada` y `STL`, con ajuste automático de escala.
- **Herramientas:** deshacer/rehacer, validación de escena, panel de activos y consola.

### Controles del editor

| Acción | Control |
| --- | --- |
| Mover / Rotar / Escalar | `W` / `E` / `R` |
| Orbitar / Zoom | Arrastrar con botón derecho / Rueda |
| Volar por la escena | Botón derecho + `WASD`, `Q`/`E` (`Shift` acelera) |
| Encuadrar | `F` |
| Probar / detener | `F5` (`Esc` también detiene) |
| Guardar mapa | `Ctrl+S` |
| Deshacer / Rehacer | `Ctrl+Z` / `Ctrl+Y` |
| Duplicar / Eliminar entidad | `Ctrl+D` / `Supr` |

## Modo de juego

| Acción | Control |
| --- | --- |
| Moverse / Correr | `WASD` / `Shift` |
| Mirar | Botón derecho + mouse, o flechas |
| Interactuar | `E` |
| Pausa (Runtime) | `Esc` |
| Reiniciar al ser atrapado (Runtime) | `R` |

## Exportar un juego

1. Guardá el mapa.
2. Elegí **Archivo → Exportar proyecto…** y una carpeta destino.

Se crea `<proyecto>_build/` con el proyecto en `game/` y el ejecutable del juego. Si el Runtime falta o está desactualizado y el código fuente está disponible, Studio lo compila automáticamente. También se puede compilar a mano con `desktop/build-game.cmd`.

## Publicar el editor

`desktop/build-release.cmd` genera un ejecutable Windows x64 autocontenido en `desktop/publish/win-x64/` y copia las plantillas. Para exportar juegos desde ese ejecutable, corré antes `desktop/build-game.cmd`.

## Formato de proyecto

```text
mi_juego/
├── project.json
├── maps/
│   └── level_01.json
└── assets/
```

Un mapa contiene `grid`, `entities`, `spawn`, `atmosphere`, `lighting`, `floorMaterial`, `wallMaterials` y `ambientAudio`. Las rutas de modelos, texturas y audio son relativas al proyecto.

## Arquitectura

| Carpeta (en `desktop/`) | Contenido |
| --- | --- |
| `HkEngine.Core` | Modelo de proyecto, lógica de juego, colisiones, validación e historial de cambios. Sin dependencias de UI. |
| `HkEngine.Rendering` | Utilidades de render y audio compartidas. |
| `HkEngine.Studio` | Editor WPF. |
| `HkEngine.Runtime` | Reproductor WPF de juegos exportados. |
| `HkEngine.Core.Tests` | Tests con xUnit. |

```powershell
dotnet test HKEngine.slnx
```

El plan para reemplazar el renderer actual está en [`docs/RENDERER_MIGRATION_PLAN.md`](docs/RENDERER_MIGRATION_PLAN.md).

## Limitaciones actuales

- El estado de la partida (ítems, interruptores) se reinicia al cambiar de mapa.
- Los interruptores cambian de estado, pero todavía no accionan otros objetos.
- No hay scripting de lógica de juego, físicas rígidas ni ECS: el mundo depende de la grilla.
- Máximo de 7 luces puntuales además del sol y la luz ambiente; las puntuales no proyectan sombras.
- Solo Windows.
