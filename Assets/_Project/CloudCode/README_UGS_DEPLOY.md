# Deploy UGS — Quadradinho (Fase 3)

Este directório contém os artefactos UGS Deployment prontos para publicação no ambiente `production` do projecto Unity Cloud (`da75591a-b2cb-4000-b624-a9b5bb6c3e72`):

1. **`QuadradinhoCloud.ccmr`** — Aponta para `CloudCode~/QuadradinhoCloud/QuadradinhoCloud.sln` (módulo C# .NET 9 autoritativo com `GetOrInitCompanyState`, `FetchMarketShock`, `PurchaseVehicle` e `SubmitDayClosure`, persistindo o saldo **`KWANZA`** e o estado da companhia directamente em **Cloud Save Protected Player Data**).
2. **`luanda_company_networth.lb`** — Leaderboard global ordenado por património líquido em Kwanzas (`Desc`, `KeepBest`), suportando a Liga Assíncrona de Luanda (50–200 companhias).
3. **`DenyPlayerCloudSaveWrites.ac`** — Política de Access Control que bloqueia escritas directas do cliente jogador em Cloud Save (`403 Forbidden`), garantindo que saldo e progressão económica só são escritos pelo servidor via Cloud Code (`ServiceToken` + `Protected`).

> **Nota sobre Unity Economy:** Desde **8 de Setembro de 2026**, o serviço legado *Unity Economy* deixou de aceitar novos projectos (*"Economy is no longer accepting new project signups"*). Seguindo o padrão oficial Unity 6, a moeda `KWANZA` e a progressão da frota operam de forma autoritativa em **Cloud Code + Cloud Save Protected + Access Control (`.ac`)**, sem depender do pacote `com.unity.services.economy`.

## Pré-requisitos para Publicar no Unity Editor (Services > Deployment) ou UGS CLI
- Conta Unity iniciada e projecto ligado a `da75591a-b2cb-4000-b624-a9b5bb6c3e72`.
- **.NET 9 SDK** instalado na máquina de desenvolvimento.
- Abrir **Window > Deployment** (ou **Services > Deployment**), seleccionar os artefactos em `Assets/_Project/CloudCode/` e clicar em **Deploy Selected**.
- **Nota sobre módulos `.ccmr` via UGS CLI:** Se o upload pelo Editor atingir o timeout interno de 10s ao enviar o pacote compilado de `QuadradinhoCloud`, usar via Unity CLI com sessão do Unity Hub activa:
  `UGS_CLI_USE_HUB_AUTH=true unity ugs deploy CloudCode~/QuadradinhoCloud/QuadradinhoCloud.sln Assets/_Project/CloudCode/DenyPlayerCloudSaveWrites.ac Assets/_Project/CloudCode/luanda_company_networth.lb`

## Modo Offline / Fallback Determinístico
Quando o jogador estiver sem ligação (ou em testes EditMode/PlayMode), `UgsCloudEconomyGateway` executa automaticamente o fallback local idêntico (`LocalAuthoritativeGateway` + `MarketSimulationEngine`) sem bloquear compras, fechos diários ou rankings da Liga de Luanda.
