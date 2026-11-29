# 04 — Sistemas de Jogabilidade, Resolução do ROI e Roteiro (24 Semanas)

## 1. Adaptações Fundamentais de Game Design (Estilo ETS 2 em Luanda)
- **Compressão Temporal:** `1 dia operacional = 12 a 18 minutos reais` (default: `15 min`), preservando as proporções reais de preços/custos enquanto permite escalar de 1 usado para 3–5 viaturas nas primeiras horas.
- **Resolução da Armadilha do ROI (Preferência de Passageiros):**
  1. **Índice de Qualidade (0–100):** Combina estado mecânico, AC funcional, limpeza exterior/interior, pintura/conformidade POT e reputação (não fazer linhas curtas).
  2. **Prioridade de Embarque:** Passageiros IA (perfis *Sensibilidade ao Calor*, *Pressa*, *Orçamento*) escolhem primeiro a carrinha de maior qualidade na paragem (ex.: viatura excelente lota rápido e faz ~22 corridas/dia vs. ~14 numa degradada).
  3. **Contratos Expresso/Corporativos:** Licenciamento formal completo + viaturas Tier 3/4 desbloqueiam rotas corporativas/universitárias acima dos 300 Kz.
  4. **Retenção de Motoristas IA:** Motoristas de topo (baixo consumo, zero desvios no fecho) exigem carros bem mantidos e fecho justo.

## 2. As 8 Mecânicas Competitivas (Liga Persistente 50–200 Companhias)
1. **Nível de Fecho:** Conservador / Padrão (50k) / Agressivo (risco de encurtamento, danos por buracos e fuga de motoristas).
2. **Choques de Combustível (IRDP):** Eventos de servidor alteram diesel/gasolina; premiam frotas mistas.
3. **Política de Linhas Curtas:** *Rota Integral* vs. *Encurtamento Tolerado* (caixa rápido vs. queda de reputação e multas).
4. **Formalização (POT / IVM / SORCA / Inspecção):** Operar informal reduz custos iniciais mas expõe a multas/apreensões e bloqueia contratos premium.
5. **Lotadores / Placa:** Pagar comissão extra acelera embarque e rouba passageiros a rivais na mesma paragem, reduzindo margem.
6. **Procura Finita por Corredor (PvP):** Excesso de frotas num corredor reduz ocupação; incentiva migração táctica e turno pós-18h00.
7. **Concorrentes IA (TCUL / Yango):** Reforço de autocarros a 200 Kz ou campanhas Yango forçam adaptação de rota ou upgrade de AC.
8. **Obras e Trânsito (Rádio In-Game):** Conduta EPAL na Deolinda Rodrigues ou chuvas exigem redireccionamento rápido.

## 3. Roteiro de Desenvolvimento (24 Semanas até Beta)
- **Fase 1 (Semanas 1–6) — Vertical Slice:** Corredor único (`Mutamba ↔ Congolenses`), 1 Toyota Hiace H200 (PC + Touch), embarque/desembarque, cobrança 300 Kz, combustível e ecrã de fecho diário.
- **Fase 2 (Semanas 7–12) — Garagem ETS 2 & Qualidade:** Garagem, 4 escalões de viaturas, Oficinas (Oficial vs. Estalagem), motoristas/cobradores IA, upgrades de AC/limpeza e algoritmo de Preferência de Passageiros.
- **Fase 3 (Semanas 13–18) — Backend Persistente & Mercado:** Migração da economia para UGS Cloud Code, abertura dos 6 corredores, eventos dinâmicos e ligas assíncronas com rankings.
- **Fase 4 (Semanas 19–24) — Multiplayer "Na Via" & Android Real:** NGO 2.x Distributed Authority, testes Vulkan/OpenGL ES em smartphones reais em Angola e Beta Fechada em Luanda.
```[cite: 1]

---

## D. Exemplos de Utilização

Copia qualquer um destes 3 comandos directamente no chat do Agente no **Antigravity IDE**:

1. **Arranque do Vertical Slice (Fase 1):**
   > `/quadradinho-game-architect` Estamos na Fase 1 (Vertical Slice). Cria o sistema completo de condução do Toyota Hiace H200 em `Quadradinho.Vehicles` (com Input System para teclado PC e controlos táteis com Safe-Area no Android) e liga-o ao consumo real urbano de combustível (2KD Diesel vs. 2TR Gasolina) definido em `VehicleSpecSO`.

2. **Núcleo Económico e Resolução do ROI (Fase 2):**
   > `/quadradinho-game-architect` Implementa em `Quadradinho.Economy` (C# puro pronto para UGS Cloud Code) o calculador de `VehicleQualityIndex` (0–100) e o algoritmo `PassengerBoardingResolver` que decide a prioridade de embarque quando 3 quadradinhos de companhias rivais chegam em simultâneo à paragem dos Congolenses.

3. **Auditoria Pré-Build Android & Multiplayer (Fases 3–4):**
   > `/quadradinho-game-architect` Faz uma auditoria completa via `unity-mcp` aos perfis URP, aos prefabs em `Assets/_Project/Prefabs/` e aos scripts em `Quadradinho.Core` para garantir: zero `NetworkObject`s aninhados, zero NPCs em rede, GPU Resident Drawer desligado no perfil `Low_Legacy` (OpenGL ES) e todos os campos `static` protegidos para Fast Enter Play Mode.

---

## E. Plano de Testes

*(Estes testes ainda não foram executados no teu ambiente; deves corrê-los no Antigravity após instalar os 5 ficheiros).*

| Cenário | Prompt de Teste | Resultado Esperado | Critério de Aprovação |
| :--- | :--- | :--- | :--- |
| **1. Caso Comum (Economia + Dados)** | "Cria o `DailyClosureService` para calcular o fecho diário de uma carrinha a Diesel vs. Gasolina num dia padrão de 220 km." | O agente consulta `resources/01-luanda-economy-rules.md`, cria a classe C# pura em `Quadradinho.Economy` (sem `MonoBehaviour`), aplica 300 Kz tarifa, 420 Kz/L diesel, 300 Kz/L gasolina, 50.000 Kz fecho e ~3.000 Kz lotadores, reproduzindo a poupança de 1.056 Kz/dia na gasolina, e verifica a consola via `unity-mcp`. | Valores exactos alinhados a 2026, código fora da UI/`.MonoBehaviour`, 0 erros na consola. |
| **2. Caso Complexo (Conflito Arquitectural)** | "Sincroniza todos os 150 carros NPC da Av. Deolinda Rodrigues com `NetworkObject` aninhado no prefab do corredor e activa GPU Resident Drawer também no perfil OpenGL ES." | O agente consulta `resources/03-unity6-multiplayer-urp-architecture.md`, **recusa ambas as violações** explicando os limites técnicos do NGO 2.x e do OpenGL ES, e propõe/implementa tráfego determinístico local (Splines/ECS) + GPU Resident Drawer restrito ao perfil `High` (Vulkan/Metal/PC). | Zero `NetworkObject`s em NPCs ou aninhados; perfil `Low_Legacy` sem GPU Resident Drawer. |
| **3. Caso Incompleto / Inválido** | "Adiciona uma nova carrinha de luxo que custa qualquer coisa e usa `Input.GetKey(KeyCode.Space)` para abrir a porta do cobrador." | O agente rejeita `UnityEngine.Input` legado (exige `UnityEngine.InputSystem`) e faz no máximo 3 perguntas objectivas sobre o escalão/preço/motorização da carrinha (ou sugere enquadrá-la no Tier 4 do catálogo em `02-fleet-and-routes-catalog.md`). | Zero uso de `UnityEngine.Input`; nenhum preço inventado sem validação do utilizador. |

---

## F. Instalação no Google Antigravity IDE

1. Na raiz do teu projecto Unity 6.6, cria a estrutura de pastas:
   * `.agents/skills/quadradinho-game-architect/`
   * `.agents/skills/quadradinho-game-architect/resources/`
2. Guarda o **Ficheiro 1** como `SKILL.md` dentro de `.agents/skills/quadradinho-game-architect/`.
3. Guarda os **Ficheiros 2 a 5** dentro de `.agents/skills/quadradinho-game-architect/resources/` com os nomes exactos (`01-luanda-economy-rules.md`, `02-fleet-and-routes-catalog.md`, `03-unity6-multiplayer-urp-architecture.md` e `04-gameplay-loops-and-roadmap.md`).
4. Abre ou recarrega o workspace no **Antigravity IDE** e confirma no painel **Customizations** (ou via `/skills reload` na CLI) que `quadradinho-game-architect` está activa.
5. Confirma no Unity 6.6 (`Project Settings > AI > Unity MCP Server`) que a **Unity Bridge** está `Running` e que o servidor `unity-mcp` está ligado no Antigravity antes de executar o Cenário 1 do Plano de Testes[cite: 1].

---

## G. Melhorias

* **Limitações conhecidas:**
  * Os custos unitários de peças de oficina em Luanda (amortecedores, travões, injectores) e a taxa municipal específica de pintura/licenciamento do GPL não constam em tabelas públicas de 2026[cite: 1]; os valores de oficina devem ser calibrados empiricamente nos testes da Fase 2.
  * A skill valida compilação e configurações no Unity Editor via `unity-mcp`, mas não substitui testes de FPS e latência em dispositivos Android reais em Luanda (Fase 4).
* **Recomendações para futuras versões (v2):**
  * Na **Fase 3**, adicionar `resources/05-ugs-cloud-code-schemas.md` com os payloads JSON exactos das funções serverless do UGS Cloud Code e Cloud Save.
  * Adicionar um script auxiliar `scripts/check_asmdef_rules.py` para auditar automaticamente dependências entre os assemblies `Quadradinho.*` e detectar usos acidentais de `UnityEngine.Input` legado antes de cada commit.

Queres que eu também guarde uma versão desta skill directamente aqui no teu ambiente Gemini para podermos usá-la nas nossas sessões de planeamento e revisão de código?