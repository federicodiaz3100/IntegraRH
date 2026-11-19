using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Data.Sqlite;
using IntegraRH.Core.Interfaces;
using IntegraRH.Core.Models;

namespace IntegraRH.Data.Migrations;

/// <summary>Migración explícita F3 de configuración. No forma parte del bootstrap ni ejecuta HTTP.</summary>
public static class F3LegajoMigration
{
    public sealed record Resultado(int InterfaceID, int ReconciliacionID, string TenantId, int Nacionalidades);

    // El esquema se prepara por separado con EnsureVariablesSchemaAsync. El lote debe existir
    // en este mismo archivo y acreditar una captura completa del maestro, nunca un catálogo copiado.
    public static async Task<Resultado> AplicarAsync(SqliteConnection conn, long loteNacionalidades,
        CancellationToken ct = default)
    {
        using var tx = conn.BeginTransaction();
        CommandDefinition Cmd(string sql, object? args = null) => new(sql, args, tx, cancellationToken: ct);
        async Task<T> Unico<T>(string sql, object? args, string motivo)
        {
            var filas = (await conn.QueryAsync<T>(Cmd(sql, args))).ToList();
            Exigir(filas.Count == 1, motivo);
            return filas[0];
        }
        async Task<int> Endpoint(string ruta, string metodo, string tabla)
            => await Unico<int>("SELECT EndpointID FROM Config_Endpoints WHERE RutaEndpoint=@ruta AND MetodoHTTP=@metodo AND TablaStagingDestino=@tabla AND EsActivo=1 AND SinApi=0",
                new { ruta, metodo, tabla }, "Endpoint ausente o ambiguo: " + ruta);

        var iface = await Unico<int>("SELECT InterfaceID FROM Config_Interfaces WHERE NombreInterface='IF_LEGAJO'", null,
            "IF_LEGAJO ausente o ambigua.");
        var snapshot = await Endpoint("/api/search-engines/employees", "GET", "Staging_GenericData");
        var alta = await Endpoint("/api/basic-employees", "POST", "Staging_GenericData");
        var modificacion = await Endpoint("/api/employee-mediator", "PUT", "Staging_GenericData");
        var paises = await Endpoint("/api/countries", "GET", "Staging_Catalogo");
        var nacionalidades = await Endpoint("/api/nationalities", "GET", "Staging_Catalogo");
        var persona = await Endpoint("/odata/v2/PerPerson?$filter=personIdExternal%20eq%20%27{{param:empleado}}%27", "GET", "Staging_GenericData");
        var personal = await Endpoint("/odata/v2/PerPersonal?$filter=personIdExternal%20eq%20%27{{param:empleado}}%27", "GET", "Staging_GenericData");
        var recon = await Unico<int>("SELECT ReconciliacionID FROM Config_Reconciliaciones WHERE InterfaceID=@iface AND Nombre='LEGAJO Empleado' AND EndpointID_Derecha=@snapshot AND CampoClave_Derecha='fileNumber' AND EsActivo=1",
            new { iface, snapshot }, "Reconciliación del empleado ausente o distinta de la prevista.");
        var paso = await Unico<ConfigInterfaceStep>("SELECT * FROM Config_InterfaceSteps WHERE InterfaceID=@iface AND ReconciliacionID=@recon AND TransformHandler='Reconcile' AND TipoPaso='CONSOLIDATE_TRANSFORM' AND EsActivo=1",
            new { iface, recon }, "Paso Reconcile ausente o ambiguo.");
        var tenant = paso.TenantId ?? "";
        Exigir(!string.IsNullOrWhiteSpace(tenant), "El tenant destino debe estar declarado en el paso.");
        foreach (var ep in new[] { snapshot, persona, personal })
        {
            var entrada = await Unico<ConfigInterfaceStep>("SELECT * FROM Config_InterfaceSteps WHERE InterfaceID=@iface AND EndpointID_Inbound=@ep AND TipoPaso='INBOUND_API' AND EsActivo=1",
                new { iface, ep }, "Entrada del empleado ausente o ambigua.");
            Exigir(entrada.OrdenPaso < paso.OrdenPaso && (ep != snapshot || entrada.TenantId == tenant), "Orden o tenant de consulta inesperado.");
        }
        foreach (var (codigo, ep) in new[] { ("C1", alta), ("C6", alta), ("C3", modificacion) })
        {
            Exigir(await conn.ExecuteScalarAsync<int>(Cmd("SELECT COUNT(*) FROM Config_ReconciliacionAcciones WHERE ReconciliacionID=@recon AND Codigo=@codigo AND Accion='ENQUEUE' AND EndpointID_Destino=@ep AND EsActivo=1", new { recon, codigo, ep })) == 1,
                "Acción del empleado distinta de la prevista: " + codigo);
            var salida = await Unico<ConfigInterfaceStep>("SELECT * FROM Config_InterfaceSteps WHERE InterfaceID=@iface AND EndpointID_Outbound=@ep AND TipoPaso='OUTBOUND_API' AND EsActivo=1",
                new { iface, ep }, "Salida del empleado ausente o ambigua.");
            Exigir(salida.TenantId == tenant && salida.OrdenPaso > paso.OrdenPaso, "Tenant u orden de salida inesperado.");
        }
        var izquierdos = await conn.ExecuteScalarAsync<string>(Cmd("SELECT EndpointsIzquierda FROM Config_Reconciliaciones WHERE ReconciliacionID=@recon", new { recon }));
        var fuentes = (izquierdos ?? "").Split(',').Select(v => int.TryParse(v.Trim(), out var n) ? n : -1).ToHashSet();
        Exigir(fuentes.Contains(persona) && fuentes.Contains(personal), "Las fuentes no pertenecen a la reconciliación.");

        async Task<string> Campo(int ep, string nombre, bool jsonPath = false)
        {
            var columnas = (await conn.QueryAsync<string>(Cmd("SELECT ColumnaStaging FROM Config_FieldMappings WHERE EndpointID=@ep AND EsActivo=1 AND " +
                (jsonPath ? "JSON_Path" : "NombreCampoDestino") + "=@nombre", new { ep, nombre }))).ToList();
            Exigir(columnas.Count == 1 && Regex.IsMatch(columnas[0], @"\AValue[0-9]{3}\z"), "Campo ausente o ambiguo: " + nombre);
            return columnas[0];
        }
        await Campo(snapshot, "idPerson"); await Campo(snapshot, "IdEmployee"); await Campo(snapshot, "fileNumber");
        await Campo(personal, "nationality"); await Campo(persona, "countryOfBirth");

        var rutas = new List<(int Ep, string Antigua, string Nueva)>();
        foreach (var (nombre, antigua, nueva) in new[]
        {
            ("LEGAJO Visma Consulta Familiares", "/api/employees/{{collect:" + snapshot + ":IdEmployee@alta:" + alta + "|fileNumber={{param:empleado}}}}/relatives", "/api/employees/{{var:idEmployee}}/relatives"),
            ("LEGAJO Visma Consulta Domicilio", "/api/addresses/{{collect:" + snapshot + ":idPerson@alta:" + alta + "|fileNumber={{param:empleado}}}}/1", "/api/addresses/{{var:idPerson}}/1"),
            ("LEGAJO Visma Consulta Documento", "/api/entity-documents?idEntity={{collect:" + snapshot + ":idPerson@alta:" + alta + "|fileNumber={{param:empleado}}}}&identityTypeId=1", "/api/entity-documents?idEntity={{var:idPerson}}&identityTypeId=1")
        })
        {
            var ep = await Unico<int>("SELECT EndpointID FROM Config_Endpoints WHERE NombreEndpoint=@nombre AND MetodoHTTP='GET' AND EsActivo=1 AND (RutaEndpoint=@antigua OR RutaEndpoint=@nueva)",
                new { nombre, antigua, nueva }, "Ruta de lectura distinta de la prevista: " + nombre);
            Exigir(await conn.ExecuteScalarAsync<int>(Cmd("SELECT COUNT(*) FROM Config_InterfaceSteps WHERE (EndpointID_Inbound=@ep OR EndpointID_Outbound=@ep) AND InterfaceID<>@iface", new { iface, ep })) == 0,
                "Un endpoint a migrar está compartido con otra interfaz.");
            var lectura = await Unico<ConfigInterfaceStep>("SELECT * FROM Config_InterfaceSteps WHERE InterfaceID=@iface AND EndpointID_Inbound=@ep AND EsActivo=1", new { iface, ep }, "Paso de lectura ausente o ambiguo.");
            Exigir(lectura.TenantId == tenant && lectura.RequiereReconciliacionID == recon, "Tenant o dependencia de lectura inesperados.");
            rutas.Add((ep, antigua, nueva));
        }

        // Prueba de procedencia: nueve páginas desde cero, todas exitosas, del mismo lote local.
        var paginas = (await conn.QueryAsync<Pagina>(Cmd("SELECT NumeroPagina,TotalPaginas,TotalRegistros,RegistrosRecibidos,Estado,HTTP_StatusCode FROM Log_PaginacionInbound WHERE LoteID=@loteNacionalidades AND EndpointID=@nacionalidades ORDER BY NumeroPagina", new { loteNacionalidades, nacionalidades }))).ToList();
        Exigir(paginas.Count == 9 && paginas.Select(p => p.NumeroPagina).SequenceEqual(Enumerable.Range(0, 9)) &&
            paginas.All(p => p.Estado == "COMPLETADO" && p.HTTP_StatusCode is >= 200 and < 300 && p.TotalPaginas == 9),
            "No se acreditan nueve páginas completas de nacionalidades desde cero.");
        var total = paginas[0].TotalRegistros;
        Exigir(total > 0 && paginas.All(p => p.TotalRegistros == total) && paginas.Sum(p => p.RegistrosRecibidos) == total,
            "La cantidad declarada de nacionalidades no coincide con la captura.");
        Exigir(await conn.ExecuteScalarAsync<int>(Cmd("SELECT COUNT(*) FROM Log_ExecutionBatches b JOIN Config_InterfaceSteps s ON s.InterfaceID=b.InterfaceID WHERE b.LoteID=@loteNacionalidades AND b.Estado='COMPLETADO' AND s.EndpointID_Inbound=@nacionalidades AND s.TipoPaso='INBOUND_API' AND s.TenantId=@tenant AND s.EsActivo=1", new { loteNacionalidades, nacionalidades, tenant })) == 1,
            "El lote de nacionalidades no tiene procedencia local completa para el tenant.");
        Exigir(await conn.ExecuteScalarAsync<int>(Cmd("SELECT COUNT(*) FROM Staging_Catalogo WHERE EndpointID=@nacionalidades AND TenantId=@tenant AND EsVigente=1 AND Origen='AUTO' AND UltimoLoteID=@loteNacionalidades", new { nacionalidades, tenant, loteNacionalidades })) == total,
            "El catálogo vigente no corresponde íntegramente a la captura local.");
        async Task Referencia(int ep, string clave, string descripcion)
        {
            var columna = await Campo(ep, "$.description", true);
            Exigir(await conn.ExecuteScalarAsync<int>(Cmd($"SELECT COUNT(*) FROM Staging_Catalogo c JOIN Log_ExecutionBatches b ON b.LoteID=c.UltimoLoteID WHERE c.EndpointID=@ep AND c.TenantId=@tenant AND c.ClaveNegocio=@clave AND c.EsVigente=1 AND c.Origen='AUTO' AND UPPER(TRIM(c.[{columna}]))=@descripcion", new { ep, tenant, clave, descripcion })) == 1,
                "Referencia de catálogo no acreditada: " + descripcion);
        }
        await Referencia(nacionalidades, "1", "ARGENTINA");
        await Referencia(paises, "3", "ARGENTINA"); await Referencia(paises, "1", "SIN DATOS");

        var mappings = new List<(TransformMapping Mapping, int Fuente, string Campo, string Traduccion)>();
        foreach (var destino in new[] { alta, modificacion })
            foreach (var (campo, fuente, origen, traduccion) in new[]
            {
            ("idNationality", personal, "nationality", "xlate:nationality:idNationality"),
            ("idCountryOfBirth", persona, "countryOfBirth", "xlate:country:idCountryOfBirth")
        })
            {
                var m = await Unico<MappingMigracion>("SELECT * FROM Config_TransformMappings WHERE InterfaceID=@iface AND ReconciliacionID=@recon AND EndpointID_Destino=@destino AND CampoDestino=@campo", new { iface, recon, destino, campo }, "Mapping del empleado ausente o ambiguo: " + campo);
                Exigir(m.EsActivo && !m.EsClaveConsolidacion && m.EsObligatorio == (destino == alta) &&
                    (m.RutaDestino ?? "") == (destino == alta ? "" : "person"), "Mapping del empleado con estructura inesperada.");
                var anterior = m.EndpointIDOrigen == 0 && string.IsNullOrEmpty(m.NombreCampoOrigen) && m.ValorConstante == "1" &&
                    m.Transformacion == "int" && !m.ExigirEquivalencia && m.TratamientoVacio == "LEGACY";
                var migrado = m.EndpointIDOrigen == fuente && m.NombreCampoOrigen == origen && m.ValorConstante is null &&
                    m.Transformacion == traduccion && m.ExigirEquivalencia && m.TratamientoVacio == "BLOQUEAR";
                Exigir(anterior || migrado, "Mapping del empleado modificado fuera del baseline F3: " + campo);
                mappings.Add((m, fuente, origen, traduccion));
            }
        var variables = new[]
        {
            new ConfigInterfaceVariable { InterfaceID=iface, Nombre="idPerson", EndpointIDOrigen=snapshot, CampoOrigen="idPerson", CampoFiltro="fileNumber", ParametroCorrelacion="empleado", EndpointIDFallback=alta, CampoCorrelacionFallback="fileNumber", RutaRespuestaFallback="$" },
            new ConfigInterfaceVariable { InterfaceID=iface, Nombre="idEmployee", EndpointIDOrigen=snapshot, CampoOrigen="IdEmployee", CampoFiltro="fileNumber", ParametroCorrelacion="empleado" }
        };
        foreach (var v in variables)
        {
            var existentes = (await conn.QueryAsync<ConfigInterfaceVariable>(Cmd("SELECT * FROM Config_InterfaceVariables WHERE InterfaceID=@InterfaceID AND Nombre=@Nombre COLLATE NOCASE", v))).ToList();
            Exigir(existentes.Count <= 1, "Variable duplicada.");
            if (existentes.Count == 1)
            {
                var e = existentes[0];
                Exigir(e.Nombre == v.Nombre && e.EndpointIDOrigen == v.EndpointIDOrigen && e.CampoOrigen == v.CampoOrigen && e.CampoFiltro == v.CampoFiltro &&
                    e.ParametroCorrelacion == v.ParametroCorrelacion && e.TipoDato == v.TipoDato && e.EndpointIDFallback == v.EndpointIDFallback &&
                    e.CampoCorrelacionFallback == v.CampoCorrelacionFallback && e.RutaRespuestaFallback == v.RutaRespuestaFallback && e.EsActivo,
                    "Variable existente distinta de la prevista: " + v.Nombre);
            }
            else await conn.ExecuteAsync(Cmd("INSERT INTO Config_InterfaceVariables (InterfaceID,Nombre,EndpointIDOrigen,CampoOrigen,CampoFiltro,ParametroCorrelacion,TipoDato,EndpointIDFallback,CampoCorrelacionFallback,RutaRespuestaFallback,EsActivo) VALUES (@InterfaceID,@Nombre,@EndpointIDOrigen,@CampoOrigen,@CampoFiltro,@ParametroCorrelacion,@TipoDato,@EndpointIDFallback,@CampoCorrelacionFallback,@RutaRespuestaFallback,1)", v));
        }
        await conn.ExecuteAsync(Cmd("INSERT INTO Config_CatalogoDominios (Codigo,Nombre,Descripcion) SELECT 'nationality','Nacionalidad','Traducción de nacionalidad del empleado.' WHERE NOT EXISTS (SELECT 1 FROM Config_CatalogoDominios WHERE Codigo='nationality')"));
        foreach (var (dominio, campo, codigo, valor, ep) in new[]
        {
            ("nationality", "idNationality", "ARG", "1", nacionalidades),
            ("country", "idCountryOfBirth", "ARG", "3", paises),
            ("country", "idCountryOfBirth", "", "1", paises)
        })
        {
            var dominioID = await Unico<int>("SELECT DominioID FROM Config_CatalogoDominios WHERE Codigo=@dominio", new { dominio }, "Dominio ausente o ambiguo.");
            var eqs = (await conn.QueryAsync<ConfigCodigoEquivalencia>(Cmd("SELECT * FROM Config_CodigoEquivalencias WHERE TenantId=@tenant AND DominioID=@dominioID AND CampoLogico=@campo AND UPPER(TRIM(CodigoOrigen))=@codigo", new { tenant, dominioID, campo, codigo }))).ToList();
            Exigir(eqs.Count <= 1 && eqs.All(e => e.ValorDestino == valor && e.EndpointIDDestino == ep && e.EsVigente), "Equivalencia conflictiva; se preserva sin sobrescribir: " + dominio + "/" + campo);
            if (eqs.Count == 0)
                await conn.ExecuteAsync(Cmd("INSERT INTO Config_CodigoEquivalencias (TenantId,DominioID,CampoLogico,CodigoOrigen,ValorDestino,EndpointIDDestino,Origen,ModificadoPor) VALUES (@tenant,@dominioID,@campo,@codigo,@valor,@ep,'AUTO','migracion-f3')", new { tenant, dominioID, campo, codigo, valor, ep }));
        }
        Exigir(await conn.ExecuteScalarAsync<int>(Cmd("SELECT COUNT(*) FROM Config_CodigoEquivalencias e JOIN Config_CatalogoDominios d USING(DominioID) WHERE d.Codigo='nationality' AND e.TenantId=@tenant AND e.CampoLogico='idNationality' AND TRIM(e.CodigoOrigen)=''", new { tenant })) == 0,
            "No se admite una equivalencia vacía de nacionalidad en esta migración.");
        foreach (var r in rutas)
            await conn.ExecuteAsync(Cmd("UPDATE Config_Endpoints SET RutaEndpoint=@Nueva WHERE EndpointID=@Ep AND RutaEndpoint=@Antigua", new { r.Ep, r.Antigua, r.Nueva }));
        foreach (var (m, fuente, campo, traduccion) in mappings)
            await conn.ExecuteAsync(Cmd("UPDATE Config_TransformMappings SET EndpointIDOrigen=@fuente,NombreCampoOrigen=@campo,ValorConstante=NULL,Transformacion=@traduccion,ExigirEquivalencia=1,TratamientoVacio='BLOQUEAR' WHERE TransformMappingID=@id",
                new { fuente, campo, traduccion, id = m.TransformMappingID }));
        tx.Commit();
        return new(iface, recon, tenant, total);
    }

    private static void Exigir(bool condicion, string motivo)
    {
        if (!condicion) throw new InvalidOperationException("Migración F3 cancelada: " + motivo);
    }
    private sealed class MappingMigracion : TransformMapping
    {
        public bool EsActivo { get; set; }
    }
    private sealed class Pagina
    {
        public int NumeroPagina { get; set; }
        public int TotalPaginas { get; set; }
        public int TotalRegistros { get; set; }
        public int RegistrosRecibidos { get; set; }
        public string Estado { get; set; } = "";
        public int HTTP_StatusCode { get; set; }
    }
}
