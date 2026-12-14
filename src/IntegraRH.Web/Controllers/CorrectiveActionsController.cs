using Microsoft.AspNetCore.Mvc;
using IntegraRH.Data.Repositories;
using IntegraRH.Core.Models;

namespace IntegraRH.Web.Controllers;

/// <summary>
/// Controlador para aplicar correcciones a errores de transform:
/// - Editar datos en staging
/// - Crear mapeos dinámicos
/// - Agregar valores a catálogos
/// </summary>
[ApiController]
[Route("api/[controller]")]
public class CorrectiveActionsController : ControllerBase
{
    private readonly SqliteRepository _repo;
    private readonly ILogger<CorrectiveActionsController> _logger;

    public CorrectiveActionsController(SqliteRepository repo, ILogger<CorrectiveActionsController> logger)
    {
        _repo = repo;
        _logger = logger;
    }

    /// <summary>
    /// Edita el valor de un campo en staging para un lote específico.
    /// </summary>
    [HttpPost("editar-staging")]
    public async Task<IActionResult> EditarStaging(
        [FromBody] EditarStagingRequest req,
        CancellationToken ct)
    {
        try
        {
            if (req == null || string.IsNullOrEmpty(req.Campo) || string.IsNullOrEmpty(req.NuevoValor))
                return BadRequest(new { error = "Campo y NuevoValor son requeridos" });

            // Actualizar todos los registros del lote para ese campo
            // Nota: En una implementación más robusta, esto debería ser más selectivo
            // (por endpoint, por registro específico, etc.)
            await _repo.UpdateStagingFieldAsync(req.LoteID, req.Campo, req.NuevoValor, ct);

            _logger.LogInformation(
                "[CorrectiveAction] Lote {LoteID}: campo '{Campo}' actualizado a '{NuevoValor}'",
                req.LoteID, req.Campo, req.NuevoValor);

            return Ok(new 
            { 
                success = true, 
                message = $"Campo '{req.Campo}' actualizado en staging",
                accion = "editar_staging",
                loteID = req.LoteID
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[CorrectiveAction] Error editando staging");
            return BadRequest(new { error = ex.Message });
        }
    }

    /// <summary>
    /// Crea un nuevo mapeo de transformación dinámicamente.
    /// </summary>
    [HttpPost("crear-mapeo")]
    public async Task<IActionResult> CrearMapeo(
        [FromBody] CrearMapeoRequest req,
        CancellationToken ct)
    {
        try
        {
            if (req == null || string.IsNullOrEmpty(req.CampoOrigen) || string.IsNullOrEmpty(req.CampoDestino))
                return BadRequest(new { error = "CampoOrigen y CampoDestino son requeridos" });

            // Crear mapeo en Config_TransformMappings
            await _repo.CrearTransformMappingAsync(
                interfaceID: req.InterfaceID,
                campoOrigen: req.CampoOrigen,
                campoDestino: req.CampoDestino,
                transformacion: req.Transformacion,
                ct: ct);

            _logger.LogInformation(
                "[CorrectiveAction] Interface {InterfaceID}: mapeo creado '{CampoOrigen}' → '{CampoDestino}' (transformación: {Transformacion})",
                req.InterfaceID, req.CampoOrigen, req.CampoDestino, req.Transformacion ?? "ninguna");

            return Ok(new 
            { 
                success = true, 
                message = $"Mapeo '{req.CampoOrigen}' → '{req.CampoDestino}' creado",
                accion = "crear_mapeo",
                interfaceID = req.InterfaceID
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[CorrectiveAction] Error creando mapeo");
            return BadRequest(new { error = ex.Message });
        }
    }

    /// <summary>
    /// Agrega un valor equivalente a un catálogo (Config_CodigoEquivalencias).
    /// </summary>
    [HttpPost("agregar-catalogo")]
    public async Task<IActionResult> AgregarCatalogo(
        [FromBody] AgregarCatalogoRequest req,
        CancellationToken ct)
    {
        try
        {
            if (req == null || string.IsNullOrEmpty(req.Dominio) || 
                string.IsNullOrEmpty(req.ValorOrigen) || string.IsNullOrEmpty(req.ValorEquivalente))
                return BadRequest(new { error = "Dominio, ValorOrigen y ValorEquivalente son requeridos" });

            // Agregar equivalencia a Config_CodigoEquivalencias
            await _repo.AgregarCodigoEquivalenciaAsync(
                dominio: req.Dominio,
                codigoOrigen: req.ValorOrigen,
                codigoDestino: req.ValorEquivalente,
                tenant: req.Tenant ?? "DEFAULT",
                ct: ct);

            _logger.LogInformation(
                "[CorrectiveAction] Catálogo {Dominio}: agregado '{ValorOrigen}' → '{ValorEquivalente}'",
                req.Dominio, req.ValorOrigen, req.ValorEquivalente);

            return Ok(new 
            { 
                success = true, 
                message = $"Equivalencia '{req.ValorOrigen}' → '{req.ValorEquivalente}' agregada al dominio '{req.Dominio}'",
                accion = "agregar_catalogo",
                dominio = req.Dominio
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[CorrectiveAction] Error agregando catálogo");
            return BadRequest(new { error = ex.Message });
        }
    }

    /// <summary>
    /// Reintentar un step fallido después de aplicar correcciones.
    /// </summary>
    [HttpPost("reintentar-step")]
    public async Task<IActionResult> ReintentarStep(
        [FromBody] ReintentarStepRequest req,
        CancellationToken ct)
    {
        try
        {
            if (req == null || req.LoteID <= 0 || req.StepID <= 0)
                return BadRequest(new { error = "LoteID y StepID son requeridos" });

            // Marcar el step como pendiente de reintento
            await _repo.MarcarStepParaReintento(req.LoteID, req.StepID, ct);

            _logger.LogInformation(
                "[CorrectiveAction] Lote {LoteID}, Step {StepID}: marcado para reintento",
                req.LoteID, req.StepID);

            return Ok(new 
            { 
                success = true, 
                message = "Step marcado para reintento. Se ejecutará en el próximo ciclo.",
                accion = "reintentar_step",
                loteID = req.LoteID,
                stepID = req.StepID
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[CorrectiveAction] Error reintentando step");
            return BadRequest(new { error = ex.Message });
        }
    }
}

/// <summary>
/// DTOs para los requests
/// </summary>
public class EditarStagingRequest
{
    public long LoteID { get; set; }
    public string? Campo { get; set; }
    public string? NuevoValor { get; set; }
}

public class CrearMapeoRequest
{
    public int InterfaceID { get; set; }
    public string? CampoOrigen { get; set; }
    public string? CampoDestino { get; set; }
    public string? Transformacion { get; set; }
}

public class AgregarCatalogoRequest
{
    public string? Dominio { get; set; }
    public string? ValorOrigen { get; set; }
    public string? ValorEquivalente { get; set; }
    public string? Tenant { get; set; }
}

public class ReintentarStepRequest
{
    public long LoteID { get; set; }
    public long StepID { get; set; }
}
