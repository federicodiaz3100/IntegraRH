using Microsoft.AspNetCore.Mvc;
using IntegraRH.Core.Interfaces;
using IntegraRH.Core.Models;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace IntegraRH.Web.Controllers
{
    /// <summary>
    /// API endpoints para ejecutar interfaces.
    /// </summary>
    [ApiController]
    [Route("api/[controller]")]
    public class InterfaceController : ControllerBase
    {
        private readonly IRepository _repo;
        private readonly ILogger<InterfaceController> _logger;

        public InterfaceController(IRepository repo, ILogger<InterfaceController> logger)
        {
            _repo = repo;
            _logger = logger;
        }

        /// <summary>
        /// Obtiene lista de todas las interfaces disponibles.
        /// </summary>
        /// <returns>Lista de interfaces</returns>
        [HttpGet("list")]
        public async Task<ActionResult<IEnumerable<object>>> ListInterfaces(CancellationToken ct = default)
        {
            try
            {
                var interfaces = await _repo.GetAllInterfacesAsync();
                var resultado = interfaces.Select(i => new
                {
                    i.InterfaceID,
                    i.NombreInterface,
                    i.Descripcion,
                    i.EsActivo
                }).ToList();

                return Ok(resultado);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[InterfaceController.ListInterfaces] Error listing interfaces");
                return StatusCode(500, new { error = ex.Message });
            }
        }

        /// <summary>
        /// Obtiene detalles de una interfaz específica.
        /// </summary>
        /// <param name="interfaceId">ID de la interfaz</param>
        /// <returns>Detalles de la interfaz</returns>
        [HttpGet("{interfaceId}")]
        public async Task<ActionResult<object>> GetInterface(int interfaceId, CancellationToken ct = default)
        {
            try
            {
                var iface = await _repo.GetInterfaceAsync(interfaceId);
                if (iface == null)
                    return NotFound(new { error = $"Interfaz {interfaceId} no encontrada" });

                return Ok(new
                {
                    iface.InterfaceID,
                    iface.NombreInterface,
                    iface.Descripcion,
                    iface.EsActivo,
                    StepsCount = iface.Steps?.Count ?? 0
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[InterfaceController.GetInterface] Error getting interface {Id}", interfaceId);
                return StatusCode(500, new { error = ex.Message });
            }
        }

        /// <summary>
        /// Obtiene lotes recientes de una interfaz.
        /// </summary>
        /// <param name="interfaceId">ID de la interfaz</param>
        /// <param name="limit">Cantidad de lotes a retornar (default: 10)</param>
        /// <returns>Lista de lotes recientes</returns>
        [HttpGet("{interfaceId}/batches")]
        public async Task<ActionResult<IEnumerable<object>>> GetRecentBatches(int interfaceId, int limit = 10, CancellationToken ct = default)
        {
            try
            {
                var batches = await _repo.GetBatchesAsync(interfaceID: interfaceId, limit: limit);
                var resultado = batches.Select(b => new
                {
                    b.LoteID,
                    b.NombreInterface,
                    b.Estado,
                    b.ModoEjecucion,
                    b.FechaInicio,
                    b.TiempoTotal_Ms,
                    b.RegistrosRecibidos,
                    b.TotalRegistrosProcesados
                }).ToList();

                return Ok(resultado);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[InterfaceController.GetRecentBatches] Error getting batches for interface {Id}", interfaceId);
                return StatusCode(500, new { error = ex.Message });
            }
        }

        /// <summary>
        /// Obtiene errores de diagnóstico de una interfaz.
        /// </summary>
        /// <param name="interfaceId">ID de la interfaz</param>
        /// <returns>Lista de errores</returns>
        [HttpGet("{interfaceId}/errors")]
        public async Task<ActionResult<IEnumerable<object>>> GetInterfaceErrors(int interfaceId, CancellationToken ct = default)
        {
            try
            {
                var allErrors = await _repo.GetTodosLosErroresDiagnosticoAsync();
                var errors = allErrors.Where(e => e.InterfaceID == interfaceId).ToList();

                var resultado = errors.Select(e => new
                {
                    e.ErrorDiagnosticoID,
                    e.LoteID,
                    e.TipoError,
                    e.EstadoError,
                    e.DetalleError,
                    e.FechaError,
                    e.FechaResolucion,
                    e.ResueltoPor,
                    e.DuracionMinutos
                }).ToList();

                return Ok(resultado);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[InterfaceController.GetInterfaceErrors] Error getting errors for interface {Id}", interfaceId);
                return StatusCode(500, new { error = ex.Message });
            }
        }

        /// <summary>
        /// Obtiene métricas de errores para una interfaz.
        /// </summary>
        /// <param name="interfaceId">ID de la interfaz</param>
        /// <returns>Métricas de errores</returns>
        [HttpGet("{interfaceId}/metrics")]
        public async Task<ActionResult<object>> GetInterfaceMetrics(int interfaceId, CancellationToken ct = default)
        {
            try
            {
                var allErrors = await _repo.GetTodosLosErroresDiagnosticoAsync();
                var errors = allErrors.Where(e => e.InterfaceID == interfaceId).ToList();

                var total = errors.Count;
                var resueltos = errors.Count(e => e.FechaResolucion.HasValue);
                var pendientes = total - resueltos;
                var duracionPromedia = errors
                    .Where(e => e.DuracionMinutos.HasValue)
                    .Select(e => (double)e.DuracionMinutos.Value)
                    .DefaultIfEmpty(0)
                    .Average();

                var errorsPorTipo = errors
                    .GroupBy(e => e.TipoError)
                    .Select(g => new { Tipo = g.Key, Cantidad = g.Count() })
                    .OrderByDescending(x => x.Cantidad)
                    .ToList();

                return Ok(new
                {
                    InterfaceID = interfaceId,
                    TotalErrores = total,
                    ErroresPendientes = pendientes,
                    ErroresResueltos = resueltos,
                    TasaResolucion = total > 0 ? Math.Round(100.0 * resueltos / total, 2) : 0,
                    DuracionPromediaMinutos = duracionPromedia > 0 ? Math.Round(duracionPromedia, 2) : 0,
                    ErroresPorTipo = errorsPorTipo
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[InterfaceController.GetInterfaceMetrics] Error getting metrics for interface {Id}", interfaceId);
                return StatusCode(500, new { error = ex.Message });
            }
        }
    }
}
