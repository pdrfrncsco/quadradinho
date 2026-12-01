# Deploy UGS — Quadradinho (Fase 3)

Este directório contém os artefactos UGS Deployment prontos para publicação no ambiente `production` do projecto Unity Cloud (`da75591a-b2cb-4000-b624-a9b5bb6c3e72`):

1. **`QuadradinhoCloud.ccmr`** — Aponta para `CloudCode~/QuadradinhoCloud/QuadradinhoCloud.sln` (módulo C# .NET 9 autoritativo com `FetchMarketShock`, `PurchaseVehicle`, `SubmitDayClosure`).
2. **`luanda_company_networth.lb`** — Leaderboard global ordenado por património líquido em Kwanzas (`Desc`, `KeepBest`), suportando a Liga Assíncrona de Luanda (50–200 companhias).
3. **`KWANZA.ecc`** — Moeda base `KWANZA` (`initial: 18.500.000`).

## Pré-requisitos para Publicar no Unity Editor (Services > Deployment)
- Conta Unity iniciada e projecto ligado a `da75591a-b2cb-4000-b624-a9b5bb6c3e72`.
- **.NET 9 SDK** instalado na máquina de desenvolvimento e caminho configurado em `Edit > Preferences > Cloud Code`.
- Abrir **Window > Deployment** (ou **Services > Deployment**), seleccionar os 3 ficheiros em `Assets/_Project/CloudCode/` e clicar em **Deploy Selected**.

## Modo Offline / Fallback Determinístico
Enquanto o módulo C# ou a Leaderboard não forem publicados na Unity Cloud Dashboard (ou quando o jogador estiver sem ligação), `UgsCloudEconomyGateway` executa automaticamente o fallback local idêntico (`LocalAuthoritativeGateway` + `MarketSimulationEngine`) sem bloquear compras, fechos diários ou rankings da Liga de Luanda.
Após publicar `QuadradinhoCloud.ccmr` em **Services > Deployment**, assinale **`Cloud Code Module Deployed = true`** no componente `UgsBootstrapBehaviour` do GameObject `UgsServicesHost` nas cenas `01_Garage_Management` e `02_Luanda_VerticalSlice`.
