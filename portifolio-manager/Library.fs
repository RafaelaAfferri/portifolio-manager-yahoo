namespace portifolio_manager


module Portfolio =

    open System


    type PortfolioResult = {
        Stocks     : string list
        Weights    : float list
        Return     : float   
        Volatility : float  
        Sharpe     : float
    }

 
    let dotProduct (a: float list) (b: float list) : float =
        List.map2 (*) a b |> List.sum


    let matVecMul (matrix: float list list) (vec: float list) : float list =
        matrix |> List.map (fun row -> dotProduct row vec)


    let mean (xs: float list) : float =
        List.sum xs / float (List.length xs)

    let dailyReturns (prices: float list) : float list =
        prices
        |> List.pairwise
        |> List.map (fun (prev, curr) -> (curr - prev) / prev)

    let buildReturnMatrix (priceMatrix: float list list) : float list list =
        let numStocks = List.length (List.head priceMatrix)
        let stockReturns =
            [ for col in 0 .. numStocks - 1 ->
                priceMatrix |> List.map (fun row -> row.[col]) |> dailyReturns ]
        let numDays = List.length (List.head stockReturns)
        [ for day in 0 .. numDays - 1 ->
            stockReturns |> List.map (fun s -> s.[day]) ]

    let portfolioReturn (returnMatrix: float list list) (weights: float list) : float =
        returnMatrix |> List.map (fun row -> dotProduct row weights) |> mean |> (*) 252.0

    let covarianceMatrix (returnMatrix: float list list) : float list list =
        let n = List.length (List.head returnMatrix)
        let numDays = float (List.length returnMatrix)
        let means =
            [ for col in 0 .. n - 1 ->
                returnMatrix |> List.map (fun row -> row.[col]) |> mean ]
        [ for i in 0 .. n - 1 ->
            [ for j in 0 .. n - 1 ->
                let s = returnMatrix |> List.sumBy (fun row -> (row.[i] - means.[i]) * (row.[j] - means.[j]))
                s / (numDays - 1.0) ] ]

    let portfolioVolatility (covMatrix: float list list) (weights: float list) : float =
        let cw  = matVecMul covMatrix weights
        let var = dotProduct weights cw
        sqrt var * sqrt 252.0

    let sharpeRatio (ret: float) (vol: float) : float =
        if vol = 0.0 then Double.NegativeInfinity else ret / vol

    let generateValidWeights (rng: Random) (n: int) (maxWeight: float) : float list option =
        let rec attempt k =
            if k = 0 then None
            else
                let raw = [ for _ in 1 .. n -> -Math.Log(rng.NextDouble() + 1e-12) ]
                let total = List.sum raw
                let w = raw |> List.map (fun x -> x / total)
                if w |> List.forall (fun wi -> wi >= 0.0 && wi <= maxWeight) then Some w
                else attempt (k - 1)
        attempt 300


    let evaluatePortfolio
        (returnMatrix : float list list)
        (covMatrix    : float list list)
        (stocks       : string list)
        (weights      : float list)
        : PortfolioResult =
        let ret = portfolioReturn returnMatrix weights
        let vol = portfolioVolatility covMatrix weights
        { Stocks = stocks; Weights = weights; Return = ret; Volatility = vol; Sharpe = sharpeRatio ret vol }

    let bestPortfolioForCombination
        (returnMatrix : float list list)
        (covMatrix    : float list list)
        (stocks       : string list)
        (numSims      : int)
        (seed         : int64)
        (maxWeight    : float)
        (progressEvery: int)
        (onProgress   : (int -> unit) option)
        : PortfolioResult option =
        let seed32 =
            let maxSeed = int64 Int32.MaxValue
            let bounded = seed % maxSeed
            if bounded < 0L then int (bounded + maxSeed) else int bounded
        let rng = Random(seed32)
        let n   = List.length stocks
        let results =
            [ for i in 1 .. numSims do
                if progressEvery > 0 && i % progressEvery = 0 then
                    match onProgress with
                    | Some callback -> callback i
                    | None -> ()
                match generateValidWeights rng n maxWeight with
                | Some w ->
                    let r = evaluatePortfolio returnMatrix covMatrix stocks w
                    if Double.IsFinite(r.Sharpe) then yield r
                | None -> () ]
        if List.isEmpty results then None
        else results |> List.maxBy (fun r -> r.Sharpe) |> Some


    let combinations (k: int) (lst: 'a list) : 'a list seq =
        let arr = Array.ofList lst
        let n   = arr.Length
        seq {
            let indices = Array.init k id
            let mutable running = true
            while running do
                yield indices |> Array.map (fun i -> arr.[i]) |> Array.toList
                let mutable i = k - 1
                while i >= 0 && indices.[i] = i + n - k do
                    i <- i - 1
                if i < 0 then running <- false
                else
                    indices.[i] <- indices.[i] + 1
                    for j in i + 1 .. k - 1 do
                        indices.[j] <- indices.[j - 1] + 1
        }
    let selectColumns (indices: int list) (matrix: 'a list list) : 'a list list =
        matrix |> List.map (fun row -> indices |> List.map (fun i -> row.[i]))


    let validatePriceMatrix (matrix: float option list list) : float list list option =
        let rows =
            matrix |> List.map (fun row ->
                if row |> List.forall Option.isSome then Some (row |> List.map Option.get)
                else None)
        if rows |> List.forall Option.isSome then Some (rows |> List.map Option.get)
        else None
