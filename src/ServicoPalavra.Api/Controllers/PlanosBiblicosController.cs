using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using ServicoPalavra.Application.Abstractions;
using ServicoPalavra.Application.PlanosBiblicos;

namespace ServicoPalavra.Api.Controllers;

[Authorize]
public sealed class PlanosBiblicosController : ApiControllerBase
{
    private readonly IPlanoBiblicoService _planos;
    private readonly ICurrentUser _currentUser;
    private readonly IPlanoBiblicoCalendarService _calendar;

    public PlanosBiblicosController(IPlanoBiblicoService planos, ICurrentUser currentUser, IPlanoBiblicoCalendarService calendar)
    {
        _planos = planos;
        _currentUser = currentUser;
        _calendar = calendar;
    }

    [HttpGet("api/planos-biblicos/ativo")]
    public async Task<IActionResult> Ativo(CancellationToken cancellationToken) =>
        OkResponse(await _planos.GetAtivoAsync(CurrentUserId(_currentUser), cancellationToken));

    [HttpGet("api/planos-biblicos/me/ativo")]
    public async Task<IActionResult> MeuAtivo(CancellationToken cancellationToken) =>
        OkResponse(await _planos.GetAtivoAsync(CurrentUserId(_currentUser), cancellationToken));

    [HttpGet("api/planos-biblicos/me/ativo/cronograma")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> CronogramaAtivo(CancellationToken cancellationToken) =>
        OkResponse(await _planos.GetCronogramaAtivoAsync(CurrentUserId(_currentUser), cancellationToken));

    [HttpGet("api/planos-biblicos/me/ativo/resumo")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> ResumoAtivo(CancellationToken cancellationToken) =>
        OkResponse(await _planos.GetResumoAtivoAsync(CurrentUserId(_currentUser), cancellationToken));

    [HttpGet("api/planos-biblicos/me/historico")]
    public async Task<IActionResult> Historico(CancellationToken cancellationToken) =>
        OkResponse(await _planos.GetHistoricoAsync(CurrentUserId(_currentUser), cancellationToken));

    [HttpPost("api/planos-biblicos")]
    [EnableRateLimiting("sensitive")]
    public async Task<IActionResult> Criar(CriarPlanoBiblicoRequest request, CancellationToken cancellationToken) =>
        OkResponse(await _planos.CriarAsync(CurrentUserId(_currentUser), request, cancellationToken));

    [HttpPost("api/planos-biblicos/alterar")]
    [EnableRateLimiting("sensitive")]
    public async Task<IActionResult> Alterar(AlterarPlanoBiblicoRequest request, CancellationToken cancellationToken) =>
        OkResponse(await _planos.AlterarAsync(CurrentUserId(_currentUser), request, cancellationToken));

    [HttpGet("api/planos-biblicos/{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken) =>
        OkResponse(await _planos.GetAsync(CurrentUserId(_currentUser), id, cancellationToken));

    [HttpGet("api/planos-biblicos/{id:guid}/dias")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Dias(Guid id, CancellationToken cancellationToken) =>
        OkResponse(await _planos.ListDiasAsync(CurrentUserId(_currentUser), id, cancellationToken));

    [HttpGet("api/planos-biblicos/{id:guid}/calendario/atrasos")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> CalendarioAtrasos(Guid id, CancellationToken cancellationToken) =>
        OkResponse(await _calendar.GetSituacaoAsync(CurrentUserId(_currentUser), id, cancellationToken));

    [HttpGet("api/planos-biblicos/{id:guid}/calendario/simulacao")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> CalendarioSimulacao(Guid id, CancellationToken cancellationToken) =>
        OkResponse(await _calendar.SimularAsync(CurrentUserId(_currentUser), id, cancellationToken));

    [HttpPost("api/planos-biblicos/{id:guid}/calendario/reajustes")]
    [EnableRateLimiting("sensitive")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> ConfirmarReajuste(Guid id, ConfirmarReajusteRequest request, CancellationToken cancellationToken) =>
        OkResponse(await _calendar.ConfirmarAsync(CurrentUserId(_currentUser), id, request.TokenSimulacao, cancellationToken));

    [HttpGet("api/planos-biblicos/progresso/posicao-atual")]
    public async Task<IActionResult> Posicao(CancellationToken cancellationToken) =>
        OkResponse(await _planos.GetPosicaoAtualAsync(CurrentUserId(_currentUser), cancellationToken));

    [HttpPost("api/planos-biblicos/dias/{diaId:guid}/concluir")]
    public async Task<IActionResult> ConcluirDia(Guid diaId, CancellationToken cancellationToken) =>
        OkResponse(await _planos.ConcluirDiaAsync(CurrentUserId(_currentUser), diaId, cancellationToken), "Dia concluido.");

    [HttpPost("api/planos-biblicos/dias/{diaId:guid}/desmarcar")]
    public async Task<IActionResult> DesmarcarDia(Guid diaId, CancellationToken cancellationToken) =>
        OkResponse(await _planos.DesmarcarDiaAsync(CurrentUserId(_currentUser), diaId, cancellationToken), "Dia desmarcado.");
}
