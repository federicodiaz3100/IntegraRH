using Microsoft.AspNetCore.Mvc;
using IntegraRH.Data.Repositories;
using System.Data;

namespace IntegraRH.Web.Controllers;

/// <summary>
/// Controlador de DEBUG - Solo para verificar estado durante desarrollo
/// ELIMINAR en producción
/// </summary>
[ApiController]
[Route("api/[controller]")]
public class DebugController : ControllerBase
{
    private readonly SqliteRepository _repo;
    private readonly ILogger<DebugController> _logger;

    public DebugController(SqliteRepository repo, ILogger<DebugController> logger)
    {
        _repo = repo;
        _logger = logger;
    }

    [HttpGet("error/{id}")]
    public async Task<IActionResult> GetError(int id, CancellationToken ct)
    {
        try
        {
            var error = await _repo.GetErrorDiagnosticoByIdAsync(id, ct);
            if (error == null)
                return NotFound();

            return Ok(new
            {
                errorId = error.ErrorDiagnosticoID,
                tipoError = error.TipoError,
                detalleError = error.DetalleError,
                contextoAtajo_JSON = error.ContextoAtajo_JSON,
                tipoAtajo = error.TipoAtajo,
                rutaAtajo = error.RutaAtajo,
                estadoAtajo = error.EstadoAtajo
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error en debug/error/{id}", id);
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpGet("schema")]
    public async Task<IActionResult> GetSchema(CancellationToken ct)
    {
        try
        {
            var columns = await _repo.GetLogErrorDiagnosticoColumnsAsync(ct);
            return Ok(new
            {
                table = "Log_ErrorDiagnostico",
                columnCount = columns.Count,
                columns = columns,
                hasContextoAtaljoJson = columns.Any(c => c.Equals("ContextoAtajo_JSON", StringComparison.OrdinalIgnoreCase))
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error en debug/schema");
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpGet("test-db")]
    public IActionResult TestDatabase()
    {
        try
        {
            return Ok(new { status = "Database accessible" });
        }
        catch (Exception ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }
}
