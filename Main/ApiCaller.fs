module ApiCaller


open System.Net.Http
open System
open System.IO
open System.Threading
open System.Text.Json
open System.Collections.Generic
open Models


let stocksDJ = [
    "AAPL"; "MSFT"; "AMZN"; "NVDA"; "V";   "GS";   "JPM"; "AXP"
    "BA";   "CAT";  "CVX";  "XOM";  "WMT"; "HD";   "MCD"; "NKE"
    "KO";   "PEP";  "PG";   "JNJ";  "MRK"; "AMGN"; "HON"; "MMM"
    "DOW";  "CRM";  "CSCO"; "INTC"; "IBM"; "UNH"
]


let dateToUnix (dateStr: string) : int64 =
    let dt = DateTime.ParseExact(dateStr, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal)
    DateTimeOffset(dt.ToUniversalTime()).ToUnixTimeSeconds()

let unixToDate (unix: int64) : string =
    DateTimeOffset.FromUnixTimeSeconds(unix).UtcDateTime.ToString("yyyy-MM-dd")


let httpClient =
    let handler = new HttpClientHandler()
    let client  = new HttpClient(handler)
    // Yahoo exige um User-Agent realista; sem isso retorna 429
    client.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (compatible; PortfolioManager/1.0)")
    client.DefaultRequestHeaders.Add("Accept", "application/json")
    client

let getFromApi (url: string) =
    task {
        let! response = httpClient.GetAsync(url)
        if response.IsSuccessStatusCode then
            return! response.Content.ReadAsStringAsync()
        else
            let! body = response.Content.ReadAsStringAsync()
            return failwithf "HTTP %d %s.\nURL: %s\nBody: %s"
                             (int response.StatusCode) response.ReasonPhrase url body
    }

let parseYahooChart (json: string) : PricePoint list =
    use doc = JsonDocument.Parse(json)
    let root = doc.RootElement

    let resultArr =
        root
            .GetProperty("chart")
            .GetProperty("result")

    if resultArr.GetArrayLength() = 0 then []
    else
        let result = resultArr.[0]

        if not (result.TryGetProperty("timestamp") |> fst) then []
        else
            let timestamps =
                result.GetProperty("timestamp").EnumerateArray()
                |> Seq.map (fun e -> e.GetInt64())
                |> Seq.toArray

            let adjcloseArr =
                result
                    .GetProperty("indicators")
                    .GetProperty("adjclose").[0]
                    .GetProperty("adjclose")
                    .EnumerateArray()
                |> Seq.toArray

            Array.zip timestamps adjcloseArr
            |> Array.choose (fun (ts, priceEl) ->
                if priceEl.ValueKind = JsonValueKind.Null then None
                else
                    Some {
                        date  = unixToDate ts
                        price = priceEl.GetDecimal()
                    }
            )
            |> Array.toList

let createEmptyCache () =
    Dictionary<string, Dictionary<string, PricePoint list>>()

let loadCache (path: string) =
    if File.Exists(path) then
        let json = File.ReadAllText(path)
        if String.IsNullOrWhiteSpace(json) then createEmptyCache ()
        else
            let opts = JsonSerializerOptions(PropertyNameCaseInsensitive = true)
            try
                let c = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, PricePoint list>>>(json, opts)
                match box c with null -> createEmptyCache () | _ -> c
            with :? JsonException -> createEmptyCache ()
    else createEmptyCache ()

let saveCache (path: string) (cache: Dictionary<string, Dictionary<string, PricePoint list>>) =
    let opts = JsonSerializerOptions(WriteIndented = true)
    File.WriteAllText(path, JsonSerializer.Serialize(cache, opts))

let yahooUrl (symbol: string) (fromDate: string) (toDate: string) : string =
    let period1 = dateToUnix fromDate
    // toDate: Yahoo é exclusivo no period2, somamos 1 dia
    let period2 = dateToUnix toDate + 86400L
    $"https://query1.finance.yahoo.com/v8/finance/chart/{symbol}?period1={period1}&period2={period2}&interval=1d&events=history&includeAdjustedClose=true"

let fetchWithCache
    (cache      : Dictionary<string, Dictionary<string, PricePoint list>>)
    (fromDate   : string)
    (toDate     : string)
    (stocksList : string list)
    =
    let periodKey = $"{fromDate}:{toDate}"

    stocksList |> List.iter (fun stock ->
        let stockCache =
            match cache.TryGetValue(stock) with
            | true, sc -> sc
            | false, _ ->
                let d = Dictionary<string, PricePoint list>()
                cache.[stock] <- d
                d

        if not (stockCache.ContainsKey(periodKey)) then
            printfn "  Buscando %s (%s → %s)..." stock fromDate toDate
            let url = yahooUrl stock fromDate toDate
            try
                let json =
                    getFromApi url
                    |> Async.AwaitTask
                    |> Async.RunSynchronously
                let points = parseYahooChart json
                stockCache.[periodKey] <- points
                printfn "    → %d pregões carregados" (List.length points)
            with ex ->
                printfn "  Erro ao buscar %s: %s" stock ex.Message
            // Pausa para evitar rate-limit do Yahoo (máx ~2000 req/hora)
            Thread.Sleep(300)
        else
            printfn "  Cache hit: %s" stock
    )


let buildPriceMatrix
    (cache      : Dictionary<string, Dictionary<string, PricePoint list>>)
    (fromDate   : string)
    (toDate     : string)
    (stocksList : string list)
    : string list * (decimal option list list) =

    let periodKey = $"{fromDate}:{toDate}"
    let dateMap   = Dictionary<string, Dictionary<string, decimal>>()

    stocksList |> List.iter (fun stock ->
        match cache.TryGetValue(stock) with
        | true, sc when sc.ContainsKey(periodKey) ->
            sc.[periodKey] |> List.iter (fun pt ->
                let priceByStock =
                    match dateMap.TryGetValue(pt.date) with
                    | true, d  -> d
                    | false, _ ->
                        let d = Dictionary<string, decimal>()
                        dateMap.[pt.date] <- d
                        d
                priceByStock.[stock] <- pt.price
            )
        | _ -> ()
    )

    let dates = dateMap.Keys |> Seq.toList |> List.sort
    let matrix =
        dates |> List.map (fun date ->
            let pbs = dateMap.[date]
            stocksList |> List.map (fun stock ->
                match pbs.TryGetValue(stock) with
                | true, p -> Some p
                | _       -> None
            )
        )
    dates, matrix
