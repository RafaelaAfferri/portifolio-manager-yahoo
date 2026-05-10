module main


open System
open System.IO
open System.Threading
open System.Threading.Tasks
open portifolio_manager
open ApiCaller

let fromDate     = "2025-07-01"
let toDate       = "2025-12-31"
let numStocksToSelect = 20
let numSimulations    = 1_000_000   // por combinação
let maxWeight         = 0.2
let cachePath         = "cache/cache.json"
let maxCombinations   = Int32.MaxValue     // todas as combinações C(30,20)
let verboseLogs       = false
let reportDir          = "reports"
let testUniverseCount = 12
let testSelectCount   = 8
let testNumSimulations = 10_000
let testMaxCombinations = 0    // 0 = todas as combinacoes no modo teste
let testMaxWeight      = 0.35

let combinationCount (n: int) (k: int) : int64 =
    let k' = min k (n - k)
    let mutable acc = 1L
    for i in 1 .. k' do
        acc <- acc * int64 (n - (k' - i)) / int64 i
    acc


let rec askYesNo (prompt: string) =
    printf "%s (s/n): " prompt
    match Console.ReadLine() with
    | null -> false
    | s ->
        match s.Trim().ToLowerInvariant() with
        | "s" | "sim" | "y" | "yes" -> true
        | "n" | "nao" | "não" | "no" -> false
        | _ ->
            printfn "Resposta inválida. Use 's' ou 'n'."
            askYesNo prompt

let printResult (r: Portfolio.PortfolioResult) =
    printfn "\n=== MELHOR CARTEIRA ==="
    printfn "Ações       : %s" (String.concat ", " r.Stocks)
    printfn "Sharpe      : %.4f" r.Sharpe
    printfn "Retorno     : %.2f%%" (r.Return * 100.0)
    printfn "Volatilidade: %.2f%%" (r.Volatility * 100.0)
    printfn "Pesos:"
    List.iter2
        (fun stock w -> printfn "  %-6s  %.2f%%" stock (w * 100.0))
        r.Stocks r.Weights


[<EntryPoint>]
let main argv =

    printfn "=== Portfolio Manager — Dow Jones ==="
    printfn "Período: %s → %s" fromDate toDate

    let useTestMode = askYesNo (sprintf "Usar modo teste (%d de %d)" testSelectCount testUniverseCount)
    let runParallel = if useTestMode then askYesNo "Rodar em paralelo" else true

    let useCache = askYesNo "Usar cache"

    let cache =
        if useCache then
            printfn "Carregando cache de %s..." cachePath
            loadCache cachePath
        else
            printfn "Ignorando cache. Buscando dados frescos..."
            createEmptyCache ()

    let stocksUniverse = if useTestMode then stocksDJ |> List.truncate testUniverseCount else stocksDJ

    printfn "\nBuscando preços das %d ações do Dow Jones..." (List.length stocksUniverse)
    fetchWithCache cache fromDate toDate stocksUniverse

    if useCache then
        printfn "Salvando cache em %s..." cachePath
        saveCache cachePath cache

    let dates, rawMatrix = buildPriceMatrix cache fromDate toDate stocksUniverse
    printfn "\nDias de pregão carregados: %d" (List.length dates)

    let floatOptMatrix : float option list list =
        rawMatrix |> List.map (List.map (Option.map float))

    let selectedCount = if useTestMode then testSelectCount else numStocksToSelect
    let effectiveNumSimulations = if useTestMode then testNumSimulations else numSimulations
    let effectiveMaxWeight = if useTestMode then testMaxWeight else maxWeight
    let effectiveMaxCombinations =
        if useTestMode then
            if testMaxCombinations <= 0 then Int32.MaxValue else testMaxCombinations
        else
            maxCombinations
    let totalComb = combinationCount (List.length stocksUniverse) selectedCount

    printfn "\nIniciando simulação Monte Carlo..."
    printfn "Combinações: C(%d,%d) = %d" (List.length stocksUniverse) selectedCount totalComb
    printfn "Simulações por combinação: %d" effectiveNumSimulations
    let totalSw = Diagnostics.Stopwatch.StartNew()

    let allCombinations =
        Portfolio.combinations selectedCount stocksUniverse
        |> Seq.truncate effectiveMaxCombinations
        |> Seq.toArray

    if runParallel then
        printfn "Processando %d combinações em paralelo..." allCombinations.Length
    else
        printfn "Processando %d combinações em série..." allCombinations.Length

    let mutable bestOverall : Portfolio.PortfolioResult option = None
    let lockObj = obj ()
    let consoleLock = obj ()
    let total = allCombinations.Length
    let mutable processed = 0
    let progressStep = max 1 (total / 100)

    let incrementProcessed () =
        if runParallel then Interlocked.Increment(&processed)
        else
            processed <- processed + 1
            processed

    let processCombination combination =
        let sw = Diagnostics.Stopwatch.StartNew()
        let doneCount = incrementProcessed ()
        if doneCount % progressStep = 0 || doneCount = total then
            let pct = (float doneCount / float total) * 100.0
            lock consoleLock (fun () ->
                printfn "Progresso: %d/%d (%.2f%%)" doneCount total pct
            )
        if verboseLogs then
            lock consoleLock (fun () ->
                printfn "[Combo %d/%d] Iniciando: %s" doneCount total (String.concat "," combination)
            )
        let indices =
            combination
            |> List.map (fun stock -> stocksUniverse |> List.findIndex (fun s -> s = stock))

        let subPriceOptMatrix = Portfolio.selectColumns indices floatOptMatrix

        match Portfolio.validatePriceMatrix subPriceOptMatrix with
        | None ->
            if verboseLogs then
                lock consoleLock (fun () ->
                    printfn "[Combo %d/%d] Dados incompletos — pulado (%.1fs)" doneCount total sw.Elapsed.TotalSeconds
                )
        | Some priceMatrix ->
            let returnMatrix = Portfolio.buildReturnMatrix priceMatrix
            if List.isEmpty returnMatrix then
                if verboseLogs then
                    lock consoleLock (fun () ->
                        printfn "[Combo %d/%d] Retornos vazios — pulado (%.1fs)" doneCount total sw.Elapsed.TotalSeconds
                    )
            else
                let covMatrix = Portfolio.covarianceMatrix returnMatrix
                let seed = combination |> List.sumBy (fun s -> int64 (s.GetHashCode()))
                let onProgress i =
                    lock consoleLock (fun () ->
                        printfn "[Combo %d/%d] Sim %d/%d" doneCount total i effectiveNumSimulations
                    )
                match Portfolio.bestPortfolioForCombination returnMatrix covMatrix combination effectiveNumSimulations seed effectiveMaxWeight 10000 (Some onProgress) with
                | None ->
                    if verboseLogs then
                        lock consoleLock (fun () ->
                            printfn "[Combo %d/%d] Sem resultado valido (%.1fs)" doneCount total sw.Elapsed.TotalSeconds
                        )
                | Some result ->
                    if verboseLogs then
                        lock consoleLock (fun () ->
                            printfn "[Combo %d/%d] Sharpe=%.4f (%.1fs)" doneCount total result.Sharpe sw.Elapsed.TotalSeconds
                        )
                    lock lockObj (fun () ->
                        match bestOverall with
                        | None -> bestOverall <- Some result
                        | Some current when result.Sharpe > current.Sharpe ->
                            bestOverall <- Some result
                            lock consoleLock (fun () ->
                                printfn "  Novo melhor Sharpe: %.4f — %s" result.Sharpe (String.concat "," result.Stocks)
                            )
                        | _ -> ()
                    )
    if runParallel then
        Parallel.ForEach(
            allCombinations,
            fun combination -> processCombination combination
        ) |> ignore
    else
        for combination in allCombinations do
            processCombination combination
    totalSw.Stop()
    printfn "\nTempo total de simulacao: %.2fs" totalSw.Elapsed.TotalSeconds

    // 4. Resultado ------------------------------------------------------------
    let reportLines = ResizeArray<string>()
    reportLines.Add(sprintf "Tempo total de simulacao: %.2fs" totalSw.Elapsed.TotalSeconds)
    reportLines.Add("")
    match bestOverall with
    | None ->
        printfn "\nNenhuma carteira válida encontrada."
        reportLines.Add("=== MELHOR CARTEIRA ===")
        reportLines.Add("Nenhuma carteira valida encontrada.")
    | Some r ->
        printResult r
        reportLines.Add("=== MELHOR CARTEIRA ===")
        reportLines.Add(sprintf "Acoes       : %s" (String.concat ", " r.Stocks))
        reportLines.Add(sprintf "Sharpe      : %.4f" r.Sharpe)
        reportLines.Add(sprintf "Retorno     : %.2f%%" (r.Return * 100.0))
        reportLines.Add(sprintf "Volatilidade: %.2f%%" (r.Volatility * 100.0))
        reportLines.Add("Pesos:")
        List.iter2
            (fun stock w -> reportLines.Add(sprintf "  %-6s  %.2f%%" stock (w * 100.0)))
            r.Stocks r.Weights

    Directory.CreateDirectory(reportDir) |> ignore
    let timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss")
    let reportPath = Path.Combine(reportDir, sprintf "resultado_%s.txt" timestamp)
    File.WriteAllLines(reportPath, reportLines)
    printfn "Arquivo de resultado: %s" reportPath

    0