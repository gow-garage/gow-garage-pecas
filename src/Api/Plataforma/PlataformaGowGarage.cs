// =============================================================================
// PLATAFORMA — o grupo NÃO precisa alterar esta pasta.
// Implementa o contrato do Gow Garage (docs/arquitetura-gow-garage.md):
//   §5 auth JWT RS256 · §6 logs JSON · §7 /metrics · /healthz · /swagger
//   banco (NpgsqlDataSource + Dapper) · OutrosModulos (chamar outra API)
//
// Configuração (variáveis de ambiente; no cluster vêm do ConfigMap "plataforma"
// e do Secret "gow-garage-pecas-db-app" — ver exemplos/deployment.yaml):
//   Modulo, Jwt__Issuer, Jwt__Audience, Jwt__PublicKeyPem,
//   Servicos__Pecas/Servicos/Orcamentos/Financeiro, ConnectionStrings__Default
// =============================================================================
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Npgsql;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;

namespace Api.Plataforma;

public static class PlataformaGowGarage
{
    public static WebApplicationBuilder AddPlataformaGowGarage(this WebApplicationBuilder builder)
    {
        var modulo = builder.Configuration["Modulo"] ?? "local";

        builder.AdicionarLogs(modulo);
        builder.AdicionarAutenticacao();

        // Erros no formato ProblemDetails (application/problem+json)
        builder.Services.AddProblemDetails();
        builder.Services.AddHttpContextAccessor();

        // Banco: um NpgsqlDataSource (pool de conexões) para o módulo inteiro.
        // Dapper mapeia colunas snake_case (preco_venda) para PrecoVenda.
        DefaultTypeMap.MatchNamesWithUnderscores = true;
        builder.Services.AddSingleton(_ =>
        {
            var cs = builder.Configuration.GetConnectionString("Default");
            if (string.IsNullOrWhiteSpace(cs))
                throw new InvalidOperationException(
                    "ConnectionStrings__Default não configurada. No cluster ela é montada no Deployment " +
                    "a partir do Secret gow-garage-pecas-db-app (ver exemplos/deployment.yaml); local: docker compose up.");
            return NpgsqlDataSource.Create(cs);
        });

        // Chamadas a outros módulos: timeout curto + repassa o token do usuário
        builder.Services.AddTransient<RepassarToken>();
        builder.Services.AddHttpClient<OutrosModulos>(http => http.Timeout = TimeSpan.FromSeconds(3))
            .AddHttpMessageHandler<RepassarToken>();

        // Métricas OpenTelemetry -> /metrics (formato Prometheus)
        builder.Services.AddOpenTelemetry()
            .ConfigureResource(r => r.AddService(modulo))
            .WithMetrics(m => m
                .AddMeter("Microsoft.AspNetCore.Hosting")      // http_server_request_duration_seconds
                .AddMeter("Microsoft.AspNetCore.Server.Kestrel")
                .AddMeter("System.Net.Http")                   // chamadas a outros módulos
                .AddMeter("System.Runtime")                    // GC, memória, threads
                .AddPrometheusExporter());

        // OpenAPI (/openapi/v1.json) + Swagger UI (/swagger) com botão "Authorize"
        builder.Services.AddOpenApi(o => o.AddDocumentTransformer<DocumentoOpenApi>());

        return builder;
    }

    public static WebApplication UsePlataformaGowGarage(this WebApplication app)
    {
        // Atrás do Traefik o prefixo "/<modulo>" é removido e vem no header
        // X-Forwarded-Prefix: guardamos em PathBase (links do Swagger corretos).
        app.Use((ctx, next) =>
        {
            var prefixo = ctx.Request.Headers["X-Forwarded-Prefix"].ToString();
            if (prefixo.StartsWith('/'))
                ctx.Request.PathBase = prefixo.Split(',')[0].Trim().TrimEnd('/');
            return next(ctx);
        });

        app.UsarLogDeRequisicoes();
        // Exceção não tratada -> 500 ProblemDetails (e log Error). Erro de binding
        // (BadHttpRequestException: "?pagina=abc", corpo ausente) é erro de quem chamou:
        // 400. Em Production o ASP.NET já responde 400; em Development ele lança a
        // exceção e, sem o seletor, o teste local mostrava 500 onde o cluster dá 400.
        app.UseExceptionHandler(new ExceptionHandlerOptions
        {
            StatusCodeSelector = ex => ex is BadHttpRequestException erro
                ? erro.StatusCode
                : StatusCodes.Status500InternalServerError,
        });
        app.UseStatusCodePages();      // 401/403/404 sem corpo -> ProblemDetails

        // Front (build do Vite copiado para wwwroot pelo Dockerfile) — anônimo
        app.UseDefaultFiles();
        app.UseStaticFiles();

        app.UseSwaggerUI(o =>
        {
            o.RoutePrefix = "swagger";
            o.SwaggerEndpoint("../openapi/v1.json", "Gow Garage — pecas");
            o.EnablePersistAuthorization();
        });

        app.UseAuthentication();
        app.UsarUsuarioNosLogs();
        app.UseAuthorization();

        // ---- Endpoints da plataforma (anônimos) ----------------------------
        app.MapGet("/healthz", Saude).AllowAnonymous().ExcludeFromDescription();
        app.MapPrometheusScrapingEndpoint("/metrics").AllowAnonymous();
        app.MapOpenApi().AllowAnonymous();

        // /api/qualquer-coisa que não existe -> 404 (e não o index.html)
        app.MapFallback("/api/{**resto}", () => Results.NotFound()).ExcludeFromDescription();
        // Demais caminhos -> index.html do front
        app.MapFallbackToFile("index.html").AllowAnonymous();

        return app;
    }

    // /healthz: 200 sempre que a app está de pé (liveness/readiness).
    // Mostra também se o banco responde — leve (select 1, 2 s), não derruba o pod.
    private static async Task<IResult> Saude(IServiceProvider sp, IConfiguration config)
    {
        string banco;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            var db = sp.GetRequiredService<NpgsqlDataSource>();
            await using var conexao = await db.OpenConnectionAsync(cts.Token);
            await conexao.ExecuteScalarAsync<int>(new CommandDefinition("select 1", cancellationToken: cts.Token));
            banco = "ok";
        }
        catch (Exception ex)
        {
            banco = $"indisponível: {ex.GetBaseException().Message}";
        }

        return Results.Ok(new
        {
            status = "ok",
            modulo = config["Modulo"] ?? "local",
            pod = Environment.MachineName,
            banco
        });
    }
}
