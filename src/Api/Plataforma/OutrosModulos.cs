// PLATAFORMA — chamar a API de OUTRO módulo do Gow Garage (ver INTEGRACAO.md).
//
//   var r = await outros.GetAsync<JsonElement?>("pecas", "api/pecas?busca=filtro");
//   if (!r.Ok) return Results.Ok(new { itens = [], aviso = r.Aviso });   // segue funcionando
//
// - URL base vem da configuração Servicos__<Modulo> (ConfigMap "plataforma"):
//   Servicos__Pecas = http://gow-garage-pecas-api.pecas.svc  ...
// - Timeout de 3 s (AddHttpClient em PlataformaGowGarage.cs).
// - Repassa o header Authorization do usuário logado (RepassarToken).
// - NUNCA lança exceção: devolve Resposta com Ok=false e um Aviso legível.
using System.Net.Http.Json;

namespace Api.Plataforma;

public sealed record Resposta<T>(bool Ok, T? Dados, int? Status, string? Aviso);

public sealed class OutrosModulos(HttpClient http, IConfiguration config, ILogger<OutrosModulos> log)
{
    public Task<Resposta<T>> GetAsync<T>(string modulo, string caminho, CancellationToken ct = default) =>
        EnviarAsync<T>(modulo, HttpMethod.Get, caminho, null, ct);

    public Task<Resposta<T>> PostAsync<T>(string modulo, string caminho, object corpo, CancellationToken ct = default) =>
        EnviarAsync<T>(modulo, HttpMethod.Post, caminho, corpo, ct);

    private async Task<Resposta<T>> EnviarAsync<T>(string modulo, HttpMethod metodo, string caminho,
        object? corpo, CancellationToken ct)
    {
        var baseUrl = config[$"Servicos:{modulo}"];
        if (string.IsNullOrWhiteSpace(baseUrl))
            return Falha<T>(modulo, null, $"módulo '{modulo}' não configurado (Servicos__{modulo})");

        var url = new Uri(new Uri(baseUrl.TrimEnd('/') + "/"), caminho.TrimStart('/'));
        try
        {
            using var req = new HttpRequestMessage(metodo, url);
            if (corpo is not null) req.Content = JsonContent.Create(corpo);
            using var resp = await http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode)
            {
                var status = (int)resp.StatusCode;
                var motivo = await MotivoAsync(resp, ct);
                return Falha<T>(modulo, status,
                    motivo is null ? $"{modulo} respondeu {status}" : $"{modulo} respondeu {status}: {motivo}");
            }
            var dados = resp.Content.Headers.ContentLength == 0 ? default : await resp.Content.ReadFromJsonAsync<T>(ct);
            return new Resposta<T>(true, dados, (int)resp.StatusCode, null);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return Falha<T>(modulo, null, $"{modulo} não respondeu em {http.Timeout.TotalSeconds:0} s");
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException)
        {
            return Falha<T>(modulo, null, $"{modulo} indisponível: {ex.Message}");
        }
    }

    // O outro módulo responde erro em ProblemDetails: "detail" (ou "title") diz o motivo,
    // ex.: 409 "Peça 12 tem 1 unidade(s); pedido de 2." — vai junto no Aviso.
    private static async Task<string?> MotivoAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        try
        {
            await using var corpo = await resp.Content.ReadAsStreamAsync(ct);
            using var json = await System.Text.Json.JsonDocument.ParseAsync(corpo, cancellationToken: ct);
            if (json.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object) return null;
            foreach (var campo in new[] { "detail", "title" })
                if (json.RootElement.TryGetProperty(campo, out var valor)
                    && valor.ValueKind == System.Text.Json.JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(valor.GetString()))
                    return valor.GetString();
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or HttpRequestException or IOException)
        {
            // corpo vazio ou não-JSON: fica só o status
        }
        return null;
    }

    private Resposta<T> Falha<T>(string modulo, int? status, string aviso)
    {
        log.LogWarning("Chamada ao módulo {ModuloDestino} falhou: {Aviso}", modulo, aviso);
        return new Resposta<T>(false, default, status, aviso);
    }
}

// Copia o "Authorization: Bearer ..." da requisição atual para a chamada ao outro módulo
// (o outro módulo enxerga o MESMO usuário — não existe token de serviço).
public sealed class RepassarToken(IHttpContextAccessor contexto) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        var auth = contexto.HttpContext?.Request.Headers.Authorization.ToString();
        if (!string.IsNullOrEmpty(auth) && req.Headers.Authorization is null)
            req.Headers.TryAddWithoutValidation("Authorization", auth);
        return base.SendAsync(req, ct);
    }
}
