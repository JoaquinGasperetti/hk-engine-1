# Plan técnico: Migración del renderer de HK Engine 1 (DX11/DX12 / Vulkan)

Actualmente **HK Engine Studio** y **HK Engine Runtime** comparten utilidades de render en `HkEngine.Rendering` sobre **`HelixToolkit.Wpf.SharpDX` 3.1.2** (DirectX 11). Esta base permite prototipar rápido, pero tiene límites concretos para competir con Unity/Unreal:

- Límite de **8 luces totales** (1 ambiente + 1 sol direccional + 7 puntuales sin sombras).
- Sin *deferred* ni *clustered forward shading*.
- Sin pipeline de *post-processing* configurable (*bloom*, *ACES tonemapping*, *SSAO*, *volumetric fog*).
- Loop de render acoplado a WPF (`DispatcherTimer` / `CompositionTarget.Rendering`).

---

## Comparativa de opciones en `.NET 10`

| Criterio | `Vortice.Windows` (DX11 / DX12) | `Silk.NET` (Vulkan / DX11 / OpenGL) |
| --- | --- | --- |
| **Plataformas** | Windows únicamente | Windows, Linux y macOS (vía MoltenVK) |
| **Curva de implementación** | Media (DX11) / Alta (DX12) | Alta (Vulkan explícito) |
| **Rendimiento / control** | Máximo en Windows; acceso directo a HLSL y DirectX 12 | Máximo multiplataforma; acceso a SPIR-V |
| **Integración con WPF** | Swapchain en `HwndHost` / D3DImage | Swapchain en `HwndHost` (o editor propio con `ImGui.NET`) |
| **Recomendación para HK Engine** | **Mejor opción a corto/mediano plazo** (mantiene foco Windows y `.NET 10`) | Ideal si en el futuro se busca exportar a Linux/macOS |

---

## Arquitectura objetivo (sin tirar `HkEngine.Core`)

```text
HkEngine.Core (net10.0, 100% independiente)
   ├── ProjectModel / Scene Graph / ECS
   ├── PlaySession / GridCollision / Physics (BepuPhysics 2)
   └── ISceneRenderer (contrato agnóstico de API gráfica)
          ├── HkEngine.Rendering (actual: HelixToolkit DX11)
          └── HkEngine.Rendering.Vortice (nuevo: DX11 / DX12 nativo)
```

### Fases sugeridas de migración

1. **Fase 1 — Contrato `ISceneRenderer` + Swapchain vacío (`HwndHost`)**
   - Crear `desktop/HkEngine.Rendering.Vortice` con `Vortice.Direct3D11` (o `Direct3D12`), `Vortice.DXGI` y `Vortice.D3DCompiler`.
   - Montar un `HwndHost` dentro de `MainWindow.xaml` para el editor y una ventana Win32 directa para `HkEngine.Runtime` (sin overhead de WPF en el ejecutable exportado).
   - Renderizar el *clear color* atmosférico con un loop propio (`fixed dt` + `present`).

2. **Fase 2 — Forward PBR básico + Assimp**
   - Reusar los buffers de geometría (`VertexPositionNormalTangentTexCoord`) y cargar modelos con Assimp.
   - Shaders HLSL (`Vertex` + `Pixel`) con *Cook-Torrance BRDF*, `Albedo`, `Normal`, `Metallic/Roughness` y `Ambient Occlusion`.

3. **Fase 3 — Sombras y luces ilimitadas (*Clustered Forward*)**
   - *Cascaded Shadow Maps* (CSM) para el sol direccional.
   - *StructuredBuffer* en GPU para luces puntuales y *spot* (dejar atrás el límite de 7 luces), con atlas de sombras para luces cercanas.

4. **Fase 4 — Post-procesado y atmósfera moderna**
   - *RenderTarget* HDR (`R16G16B16A16_Float`).
   - Pasadas de **Bloom**, **SSAO**, **Height/Distance Fog** y **ACES Filmic Tonemapping**.
   - Reemplazar `GridCollision` por **BepuPhysics 2** en `HkEngine.Core`.

---

## Cómo correr los tests actuales

```powershell
dotnet test HKEngine.slnx
```
