# 02 — Catálogo de Viaturas, Oficinas e Mapa Operacional de Luanda

Fonte única de verdade para `VehicleSpecSO`, sistema de manutenção e `RouteCorridorSO`.

## 1. Hierarquia de Viaturas (Preços Reais AngoCarro 2025–2026)
Nota de nomenclatura: "Quadradinho" refere-se ao **Toyota Hiace (H200)**; o equivalente Hyundai é o **Hyundai H-1 (Starex / Staria)**.

| Tier | Modelos Reais | Faixa de Preço (Default Jogo) | Motorização & Capacidade | Payback Real (Fecho 50k × 24d) | Papel no Jogo |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **Tier 1: Entrada ("Batalha")** | Nissan Urvan (2012–2018), Jinbei Haise, Hiace antiga degradada | 4,75M–10,0M Kz (`7.500.000 Kz`) | Diesel ou Gasolina; 14–15 lug.; AC avariado | ~10,3 meses (730k Kz/mês líq.) | Primeiro carro; capital inicial rápido, desgaste alto, baixa atratividade. |
| **Tier 2: Padrão ("Pão-nosso")** | Toyota Hiace H200 usada (2013–2016), King Long (2019) | 6,7M–14,5M Kz (`13.500.000 Kz`) | **2KD-FTV** 2.5L Diesel (11,5 L/100km urb.) ou **2TR-FE** 2.7L Gasolina (14,5 L/100km urb.); 15 lug.; depósito 70 L | ~16,5 meses (820k Kz/mês líq.) | Espinha dorsal da frota; escolha táctica Diesel vs. Gasolina. |
| **Tier 3: Conforto ("Executivo")** | Hyundai H-1 (2016–2020), Hiace Semi-Nova (2018–2020, "nunca fez táxi") | 14,0M–28,91M Kz (`18.500.000 Kz` H-1 / `19.500.000 Kz` ref.) | Diesel ou Gasolina; AC funcional; 12–15 lug. | ~22,2 meses (880k Kz/mês líq.) | Bónus de Preferência de Passageiros em corredores exigentes; "motor selado". |
| **Tier 4: Topo ("Frota Nova")** | Toyota Hiace 0 Km (2024–2026), Mercedes Sprinter (2019), Staria | 24,95M–43,80M Kz (`41.950.000 Kz` Hiace 0 km) | Diesel 2KD / 1GD-FTV 2.8L ou V6 3.5L; 14–16 lug. (common-rail sensível a mau combustível/EGR) | ~45,6 meses (920k Kz/mês líq.) | Prestígio, fiabilidade máxima, desbloqueia contratos expresso/corporativos >300 Kz. |

## 2. Sistema de Oficinas (Escolha Táctica)
- **Circuito Informal (Estalagem / Viana KM 22):** Reparação barata e rápida; menor durabilidade da peça; aumenta risco de reprovação na Inspecção Técnica e reduz valor de revenda.
- **Oficina Oficial Certificada (CFAO Mobility / Toyota de Angola, MForce, Caetano, Daimic + especialistas AC AtasFrio / estética Previne):** Custo superior e maior tempo de imobilização; peças originais com garantia, preserva estatuto "motor selado", eleva Índice de Qualidade e valor de revenda.

## 3. Mapa Operacional de Luanda — Os 6 Corredores-Arquétipo
Geometria radial a partir do triângulo central (**Mutamba – São Paulo – Largo 1.º de Maio – Kinaxixe**) com o **Terminal dos Congolenses (05h00–20h00)** como hub principal e a **Via Expressa** (Benfica–Cacuaco) como anel periférico (picos severos: **07h30–10h00** e **16h00–19h00**).

1. **`01_Circuito_Central` (Vertical Slice — Fase 1):** Mutamba ↔ São Paulo ↔ Congolenses ↔ Kinaxixe. Procura muito alta/regular; fiscalização frequente; distâncias curtas, rota inicial segura.
2. **`02_Corredor_Leste_Viana`:** Congolenses ↔ Estalagem ↔ Viana ↔ Zango (Av. Deolinda Rodrigues, 14 km). Procura massiva nos picos; obras EPAL e desgaste severo de suspensão; acesso rápido a peças na Estalagem.
3. **`03_Corredor_Sul_Classico`:** Aeroporto 4 de Fevereiro / Gamek ↔ Benfica (Av. 21 de Janeiro, 14–21 km). Arena do **dilema das "linhas curtas"** (fraccionar em 3 troços dá caixa imediato mas destrói reputação e atrai multas).
4. **`04_Eixo_Sul_Novo`:** Kilamba ↔ Camama / Talatona ↔ Nova Vida / Gamek (Av. Pedro de Castro Van-Dúnem Loy, 11 km). Passageiros exigentes (AC e limpeza obrigatórios); concorrência directa da Yango/Heetch.
5. **`05_Corredor_Norte`:** Cacuaco ↔ Boavista / Porto ↔ Largo 1.º de Maio / São Paulo. Comércio intenso, pavimento irregular; rentável para frotas robustas ou a gasolina.
6. **`06_Turno_Pos18h`:** Congolenses / Mutamba ↔ Periferias (Benfica / Viana / Cacuaco). Excesso extremo de procura quando rivais recolhem às 18h00; 100% ocupação imediata + bónus de reputação, mas fadiga elevada e risco nocturno.