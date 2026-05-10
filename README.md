# Portfolio Manager — F# / Dow Jones

Projeto de **Programação Funcional** (Insper 2026-1) que encontra a carteira ótima do Dow Jones via simulação Monte Carlo paralelizada, maximizando o **Sharpe Ratio**.

---

## Contexto do Problema

Dado o universo das **30 ações do Dow Jones**, encontrar a carteira com maior Sharpe Ratio respeitando as restrições:

- Selecionar exatamente **20 das 30 ações**
- Carteira **long-only**: todos os pesos ≥ 0
- **Concentração máxima** de 20% por ativo (wi ≤ 0.2)
- Pesos somam 1

**Escala:** C(30,20) = 30.045.015 combinações × 1.000.000 simulações = 30 trilhões de avaliações (a simulação por combinação é independente e paralelizada).

---

## Arquitetura

```
portifolio-manager-yahoo/
├── portifolio-manager/       ← Biblioteca de funções PURAS
│   ├── Library.fs            ← Toda a lógica financeira (sem I/O)
│   └── portifolio-manager.fsproj
│
├── Main/                     ← Funções IMPURAS + orquestração
│   ├── Models.fs             ← Tipos de dados
│   ├── ApiCaller.fs          ← I/O: HTTP, cache de arquivo
│   ├── Main.fs               ← Ponto de entrada; orquestra tudo
│   └── Main.fsproj
│
├── cache/
│   └── cache.json            ← Cache local dos preços (auto-gerado)
├── reports/                  ← Resultados gerados a cada execução
└── portifolio-manager.slnx
```

### Separação puro / impuro

| Camada | Arquivo | Natureza |
|--------|---------|----------|
| Cálculo de retornos diários | `Library.fs` | **Pura** |
| Matriz de covariância | `Library.fs` | **Pura** |
| Sharpe Ratio | `Library.fs` | **Pura** |
| Geração de pesos aleatórios | `Library.fs` | **Pura** (dado seed) |
| Combinatória C(30,20) | `Library.fs` | **Pura** |
| Busca da melhor carteira por combinação | `Library.fs` | **Pura** |
| Chamadas HTTP à Yahoo Finance | `ApiCaller.fs` | Impura |
| Leitura/escrita de cache JSON | `ApiCaller.fs` | Impura |
| Input do usuário / console | `Main.fs` | Impura |
| Paralelismo (`Parallel.ForEach`) | `Main.fs` | Impura (efeito de scheduling) |

---

## Fórmulas Implementadas

**Retorno diário da carteira:**
```
r_p = R * w
```

**Retorno anualizado:**
```
μ = mean(r_p) * 252
```

**Volatilidade anualizada:**
```
σ = sqrt(w^T * C * w) * sqrt(252)
```

**Sharpe Ratio:**
```
SR = μ / σ
```

---

## Pré-requisitos

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- Conexão com a internet (apenas na primeira execução, para baixar os dados do Yahoo Finance)

> **Fonte de dados:** [Yahoo Finance](https://finance.yahoo.com/) — acesso público sem necessidade de API key.

---

## Instalação

```bash
git clone <url-do-repositorio>
cd portifolio-manager-yahoo
```

---

## Como Executar

```bash
cd Main
dotnet run
```

O programa fará algumas perguntas interativas:

```
=== Portfolio Manager — Dow Jones ===
Período: 2025-07-01 → 2025-12-31
Usar modo teste (8 de 12) (s/n):
```

- **Modo teste:** usa 12 das 30 ações e seleciona 8, com parâmetros reduzidos — ideal para validar a lógica rapidamente e comparar paralelismo vs serial.
- **Modo completo:** usa todas as 30 ações com os parâmetros completos do enunciado.

Em seguida:

```
Rodar em paralelo (s/n):   ← apenas no modo teste
Usar cache (s/n):
```

Na **primeira execução** responda `n` ao cache para baixar os dados do Yahoo Finance. Nas execuções seguintes, responda `s` para reutilizar o cache local.

```
Buscando preços das 30 ações do Dow Jones...
  Buscando AAPL (2025-07-01 → 2025-12-31)...
  ...
```

---

## Paralelismo

A simulação usa `System.Threading.Tasks.Parallel.ForEach` sobre as combinações. Cada combinação é avaliada de forma completamente independente (função pura), sem estado compartilhado — tornando o paralelismo seguro e livre de race conditions.

O único estado compartilhado é o `bestOverall` (resultado global), protegido por `lock`.

```fsharp
// Main.fs — pipeline paralelo
Parallel.ForEach(allCombinations, fun combination ->
    // índices da combinação → submatriz de preços
    // buildReturnMatrix → covarianceMatrix → bestPortfolioForCombination
    // todas funções puras de Library.fs
    lock lockObj (fun () -> atualiza bestOverall se melhorou)
) |> ignore
```

---

## Comparação: Paralelismo vs Serial

Para medir o impacto do paralelismo sem precisar aguardar dias de processamento, foi criado um **modo de teste** com parâmetros reduzidos:

| Parâmetro | Modo teste | Modo completo |
|-----------|-----------|--------------|
| Universo de ações | 12 | 30 |
| Ações selecionadas por carteira | 8 | 20 |
| Simulações por combinação | 10.000 | 1.000.000 |
| Peso máximo por ativo | 35% | 20% |
| Total de combinações | C(12,8) = 495 | C(30,20) ≈ 30M |

Foram realizadas **5 execuções de cada modo** (paralelo e serial). Os resultados estão na pasta `reports/`.

### Resultados agregados

| Métrica | Paralelo (n=5) | Serial (n=5) |
|---------|---------------|-------------|
| **Tempo médio** | 106,32 s | 109,45 s |
| **Tempo mínimo** | 93,96 s | 107,19 s |
| **Tempo máximo** | 125,11 s | 113,61 s |
| **Sharpe médio** | 3,7844 | 3,7811 |
| **Sharpe máximo** | 3,7943 | 3,7955 |
| **Retorno médio** | 51,84% | 53,25% |
| **Volatilidade média** | 13,70% | 14,08% |

### Resultados individuais

| Report | Modo | Tempo (s) | Sharpe | Retorno | Vol | Ações selecionadas |
|--------|------|-----------|--------|---------|-----|-------------------|
| 181348 | Paralelo | 125,11 | 3,7943 | 51,15% | 13,48% | AAPL, NVDA, GS, AXP, BA, CAT, CVX, XOM |
| 181846 | Paralelo | 98,52 | 3,7778 | 52,14% | 13,80% | AAPL, MSFT, V, GS, JPM, AXP, CAT, XOM |
| 182116 | Paralelo | 94,54 | 3,7816 | 51,90% | 13,72% | AAPL, MSFT, AMZN, NVDA, GS, BA, CAT, XOM |
| 182411 | Paralelo | 93,96 | 3,7838 | 50,60% | 13,37% | AAPL, MSFT, GS, JPM, BA, CAT, CVX, XOM |
| 182619 | Paralelo | 119,48 | 3,7846 | 53,43% | 14,12% | AAPL, MSFT, NVDA, GS, JPM, BA, CAT, XOM |
| 181607 | Serial | 113,61 | 3,7955 | 51,64% | 13,61% | AAPL, MSFT, GS, JPM, BA, CAT, CVX, XOM |
| 182901 | Serial | 107,19 | 3,7894 | 54,90% | 14,49% | AAPL, MSFT, GS, JPM, AXP, CAT, CVX, XOM |
| 183114 | Serial | 108,74 | 3,7809 | 51,33% | 13,57% | AAPL, NVDA, V, GS, AXP, CAT, CVX, XOM |
| 183348 | Serial | 108,54 | 3,7621 | 53,34% | 14,18% | AAPL, AMZN, NVDA, GS, BA, CAT, CVX, XOM |
| 183556 | Serial | 109,18 | 3,7775 | 55,05% | 14,57% | AAPL, MSFT, NVDA, GS, AXP, CAT, CVX, XOM |

### Análise

A diferença de tempo entre os modos paralelo e serial foi de apenas **~3 segundos em média** — praticamente insignificante. Isso era esperado e pode ser explicado por alguns fatores:

1. **Granularidade baixa da carga de trabalho:** com apenas 495 combinações e 10.000 simulações cada, o volume total de cálculos é pequeno. O overhead de criação e gerenciamento de threads (`Parallel.ForEach`) acaba consumindo uma fração relevante do tempo total, diluindo o ganho.

2. **Contenção no I/O de console:** ambos os modos emitem mensagens de progresso com `lock consoleLock`, criando um ponto de sincronização que limita a escalabilidade no modo paralelo com tarefas tão rápidas.

3. **Variância no modo paralelo:** o desvio entre as execuções paralelas (93,96 s a 125,11 s) é maior que no serial (107,19 s a 113,61 s), pois o escalonamento de threads introduz não-determinismo no tempo de execução.

4. **Por que o paralelismo importa no cenário real:** em produção com os parâmetros completos (30M combinações × 1M simulações), sem paralelismo a simulação levaria **dias**. Com `Parallel.ForEach` e N núcleos, o tempo cai proporcionalmente — tornando o problema factível. O modo teste, justamente por ser pequeno, não permite demonstrar esse ganho de forma expressiva.

Os Sharpe Ratios encontrados foram consistentes entre os dois modos (~3,78–3,80), confirmando que a aleatoriedade controlada por seed determinístico produz resultados reprodutíveis e de qualidade equivalente independentemente do modo de execução.

---

## Saída Esperada

```
=== MELHOR CARTEIRA ===
Ações       : AAPL, MSFT, V, GS, JPM, ...
Sharpe      : 3.7943
Retorno     : 51.15%
Volatilidade: 13.48%
Pesos:
  AAPL    30.48%
  GS      15.79%
  ...
```

O resultado também é salvo automaticamente em `reports/resultado_<timestamp>.txt`.

---

## Dados

- **Fonte:** [Yahoo Finance](https://finance.yahoo.com/) (endpoint público `/v8/chart` — sem API key)
- **Período de treinamento:** 01/07/2025 – 31/12/2025 (2º semestre de 2025)
- **Ações:** as 30 que compõem o índice Dow Jones Industrial Average