# 03 — Arquitectura Técnica: Unity 6.6, URP PC/Android, NGO 2.x e UGS

Especificação obrigatória para código, pacotes, cenas e perfis de build.

## 1. Versão e Pacotes Essenciais (`Packages/manifest.json`)
- **Motor:** Unity 6.6 (6000.6), template **Universal 3D (URP)**.
- **Pacotes obrigatórios:**
  - `com.unity.inputsystem` (Teclado/Volante PC + Touch Android; nunca usar `UnityEngine.Input`).
  - `com.unity.netcode.gameobjects` (v2.6+ com `DistributedAuthorityTransport`).
  - `com.unity.services.multiplayer`, `com.unity.services.cloudcode`, `com.unity.services.cloudsave`, `com.unity.services.economy`, `com.unity.services.leaderboards`.
  - `com.unity.splines` (tráfego ambiente leve) ou Unity Entities (ECS) para artérias congestionadas.
  - `com.unity.cinemachine` (câmaras exterior/interior Hiace e garagem).
  - `AI Assistant` (para Unity MCP Server).

## 2. Estrutura de Pastas e Assembly Definitions (`Assets/_Project/`)
- `Scripts/Core/` → `Quadradinho.Core.asmdef` (bootstrap, relógio comprimido, reset de estados estáticos).
- `Scripts/Economy/` → `Quadradinho.Economy.asmdef` (C# puro sem `MonoBehaviour`, pronto para UGS Cloud Code).
- `Scripts/Vehicles/` → `Quadradinho.Vehicles.asmdef` (física, combustível, desgaste, qualidade).
- `Scripts/World/` → `Quadradinho.World.asmdef` (corredores, paragens, procura, tráfego local determinístico).
- `Scripts/Networking/` → `Quadradinho.Networking.asmdef` (NGO 2.x).
- `Scripts/UI/` → `Quadradinho.UI.asmdef` (UI Toolkit + Safe-Area).
- `Scripts/Editor/` → `Quadradinho.Editor.asmdef` (apenas plataforma Editor).
- Assets: `Art/`, `Audio/`, `Data/` (ScriptableObjects), `Prefabs/`, `Scenes/` (`00_Bootstrap`, `01_Garage_Management`, `02_Luanda_VerticalSlice`), `Settings/`, `UI/`.

## 3. Perfis Gráficos URP (PC + Hardware Android em Angola)
- **Perfil `High` (PC DirectX/Vulkan, Android Vulkan, iOS Metal):**
  - Caminho `Forward+`, `SRP Batcher` activo.
  - `GPU Resident Drawer` em `Instanced Drawing` + `GPU Occlusion Culling` activo.
  - `Project Settings > Graphics > BatchRendererGroup Variants` = `Keep All`.
- **Perfil `Low_Legacy` (Android OpenGL ES — obrigatório para gama de entrada):**
  - Caminho `Forward` leve, **`GPU Resident Drawer` DESACTIVADO** (incompatível com OpenGL ES).
  - Sombras simplificadas, distâncias de LOD curtas e carregamento modular por bairros (Content Directory System).

## 4. Regras de Multiplayer Híbrido
- **Camada 1 — Economia Persistente 24/7 (UGS Cloud Code):** Compra/melhoria de viaturas, fecho diário, eventos de combustível, multas, licenças e quota de mercado executam exclusivamente no servidor.
- **Camada 2 — Presença "Na Via" (NGO 2.6+ Distributed Authority):**
  - Proibido aninhar `NetworkObject`s em prefabs antes do *spawn*.
  - Proibido sincronizar carros NPC ou peões individuais. Sincronizar apenas os quadradinhos dos jogadores humanos (`NetworkTransform` com interpolação + *Object Pooling*).
  - Gerar tráfego ambiente localmente a partir de uma semente determinística de densidade por hora do dia.
  - Usar **Multiplayer Play Mode** do Unity 6 para testar múltiplas instâncias no Editor.

## 5. Unity 6.6 — Fast Enter Play Mode
- Como o Domain Reload está desactivado por defeito, qualquer estado `static` deve ser reinicializado explicitamente usando `[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]`.