// =============================================================================
// Gow Garage — módulo pecas
//
// A pasta Plataforma/ já resolve o contrato (não precisa mexer):
//   login (JWT do portal), logs JSON, /metrics, /healthz, /swagger, banco,
//   chamada a outros módulos (OutrosModulos) e o front em wwwroot.
//
// O trabalho do grupo começa em Exemplo/ — troquem pelo domínio de vocês
// (ver GOW-GARAGE.md). Todo endpoint em /api/... já exige token.
// =============================================================================
using Api.Exemplo;
using Api.Integracao;
using Api.Pecas;
using Api.Plataforma;   // AddPlataformaGowGarage / UsePlataformaGowGarage — não remover

var builder = WebApplication.CreateBuilder(args);
builder.AddPlataformaGowGarage();

// Registrem aqui os serviços de vocês, se precisarem. Ex.:
// builder.Services.AddScoped<PecasRepositorio>();

var app = builder.Build();
app.UsePlataformaGowGarage();

// Endpoints do módulo (Pecas/PecasEndpoints.cs)
app.MapPecas();

// /api/exemplo continua: os outros módulos testam a integração com /api/exemplo/chamar/pecas
app.MapExemplo();
app.MapIntegracao();   // bônus: chamadas a outros módulos (INTEGRACAO.md)

app.Run();
