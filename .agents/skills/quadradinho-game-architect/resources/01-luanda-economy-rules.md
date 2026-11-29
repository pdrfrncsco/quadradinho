# 01 — Economia Real do Mercado de Táxis de Luanda (2026)

Fonte única de verdade para balanceamento económico, `EconomyConfigSO` e contratos de servidor (UGS Cloud Code).

## 1. Dimensão do Mercado e Papéis Operacionais
- **Frota estimada em Luanda:** >50.000 viaturas em circulação (apenas ~12.000 ou 24% licenciadas; 76% informais).
- **Quota de mobilidade:** 66% dos residentes usam táxis colectivos como transporte principal (vs. 36% a pé, 27% moto-táxis). Gasto médio do residente: >40.000 Kz/mês (face ao Salário Mínimo Nacional de 100.000 Kz em grandes empresas e 50.000 Kz em micro-empresas).
- **Quatro papéis por carrinha (15 lugares):**
  1. **Proprietário ("Patrão"):** Recebe o **"fecho" diário fixo (50.000 Kz/dia)**; paga reparações pesadas e documentação.
  2. **Motorista:** Conduz em jornadas longas (05h00–20h00; muitos recolhem às 18h00 após bater o fecho); responde pela entrega do fecho e integridade do carro.
  3. **Cobrador:** Opera a porta deslizante, chama passageiros, cobra 300 Kz e gere trocos. Divide o remanescente líquido com o motorista (referência de simulação: 65% motorista / 35% cobrador).
  4. **Lotador:** Angaria passageiros nos terminais e cobra gorjeta/contribuição informal pela "placa" (~3.000 Kz/dia estimados).

## 2. Tarifas e Paradoxo dos Combustíveis (2026)
- **Tarifa oficial (ANTT, desde Julho 2025):** `300 Kz` por corrida até 16 km.
- **Preços oficiais de combustível (Junho 2026 — IRDP):**
  - **Gasolina:** `300 Kz/L` (fixa desde Junho 2023; cartão de subvenção de 160 Kz terminou em Abril 2024).
  - **Gasóleo (Diesel):** `420 Kz/L` (subiu de 135 → 200 → 300 → 400 → 420 Kz/L).
  - **Anomalia económica 2026:** O gasóleo custa ~40% mais que a gasolina em Angola.
- **Conta Diária Padrão (220 km urbanos, 18 corridas × 13,5 passageiros = 72.900 Kz brutos):**
  - **Fecho do Patrão:** `50.000 Kz` (68,6% da receita bruta).
  - **Combustível Hiace Diesel (11,5 L/100km urbano = 25,3 L):** `10.626 Kz/dia`.
  - **Combustível Hiace Gasolina 2TR-FE (14,5 L/100km urbano = 31,9 L):** `9.570 Kz/dia`.
  - **Vantagem Gasolina:** Poupa `1.056 Kz/dia` (`25.344 Kz/mês` em 24 dias úteis).
  - **Lotadores/Placa:** `~3.000 Kz/dia`.
  - **Sobra da Tripulação (cenário Diesel):** `9.274 Kz/dia` (~6.028 Kz motorista / ~3.246 Kz cobrador).

## 3. Conformidade Legal, Impostos e Multas
- **Projecto POT (GPL, Jan 2026):** Caracterização obrigatória de transportes ocasionais de passageiros (Dec. Pres. n.º 128/10) para combater informalidade.
- **Licenciamento (referência ANTT):** `52.800 Kz` (actividade) / `35.200 Kz` (veículo, caduca a 31 de Dezembro). Multa por operar sem licença: `79.500 Kz`. *(Usar como ordem de grandeza de jogo; tabela municipal específica do GPL não publicada).*
- **IVM (AGT, anual Jan–Jun):** `9.200 Kz/ano` (>2.401 cc, ex.: Hiace 2.5L/2.7L) ou `6.750 Kz/ano` (1.801–2.400 cc). Atraso: multa até 25%.
- **Seguro Obrigatório (SORCA Táxi Colectivo — proposta ARSEG):** `95.000 Kz` (≤1.500 cc), `108.900 Kz` (1.501–2.500 cc), `119.451 Kz` (>2.500 cc).
- **Inspecção Técnica Periódica:** `15.000 – 27.500 Kz` (default de jogo: `20.000 Kz`). Multas por infracção: `25.000 – 125.000 Kz`.
- **Multas Rodoviárias (base UCF ~88 Kz):** `2.640 Kz` (30 UCF) a `105.600 Kz` (1.200 UCF); graves até `528.000 Kz` (6.000 UCF).

## 4. Concorrentes Externos (Eventos IA do Servidor)
- **Autocarros (TCUL / Privados — Passe GiraMais):** Tarifa `200 Kz` (sem dinheiro vivo). Oferta deficitária (TCUL precisa de ≥800 autocarros; reforços graduais de +80/+300 criam eventos temporários de queda de procura em corredores específicos).
- **Apps de Mobilidade (Yango, Heetch, inDrive, Bolt, UGO):** Yango desde `550 Kz` (taxa parceiros 13%); Heetch Baza `2.300–3.000 Kz`. Captam passageiros que exigem AC, conforto e segurança.
- **Moto-Táxis (Kupapatas):** 27% de utilização; dominam acessos internos e contornam congestionamentos.