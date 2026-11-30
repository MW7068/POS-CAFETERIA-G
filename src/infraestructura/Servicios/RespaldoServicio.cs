using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using PosCafeteria.Dominio.Contratos;
using PosCafeteria.Infraestructura.Persistencia;

namespace PosCafeteria.Infraestructura.Servicios;

public sealed class RespaldoServicio : IRespaldoServicio
{
    private readonly CafeteriaDbContext _contexto;

    public RespaldoServicio(CafeteriaDbContext contexto)
    {
        _contexto = contexto ?? throw new ArgumentNullException(nameof(contexto));
    }

    public async Task<ResultadoOperacion<ResultadoRespaldoDto>> CrearRespaldoAsync(
        string rutaDestino,
        AutorizacionAdminRequest autorizacion)
    {
        if (string.IsNullOrWhiteSpace(rutaDestino))
        {
            return ResultadoOperacion<ResultadoRespaldoDto>.Fallo(
                CodigosErrorPos.Validacion,
                "Debe indicar la ruta de destino para el respaldo.");
        }

        var validacionAdmin = await AutorizacionAdminHelper.VerificarAdminAsync(_contexto, autorizacion);
        if (!validacionAdmin.Exitoso)
        {
            return ResultadoOperacion<ResultadoRespaldoDto>.Fallo(
                validacionAdmin.Error!.Codigo,
                validacionAdmin.Error.Mensaje);
        }

        string? rutaBdOrigen = ObtenerRutaBaseDatos();
        if (string.IsNullOrWhiteSpace(rutaBdOrigen) || !File.Exists(rutaBdOrigen))
        {
            return ResultadoOperacion<ResultadoRespaldoDto>.Fallo(
                CodigosErrorPos.NoEncontrado,
                "No se encontró el archivo de base de datos de origen.");
        }

        string destinoCompleto = Path.GetFullPath(rutaDestino.Trim());
        if (File.Exists(destinoCompleto))
        {
            return ResultadoOperacion<ResultadoRespaldoDto>.Fallo(
                CodigosErrorPos.ConflictoRespaldo,
                "Ya existe un archivo de respaldo en la ruta de destino.");
        }

        string? carpetaDestino = Path.GetDirectoryName(destinoCompleto);
        if (!string.IsNullOrWhiteSpace(carpetaDestino))
        {
            Directory.CreateDirectory(carpetaDestino);
        }

        await _contexto.Database.CloseConnectionAsync();
        File.Copy(rutaBdOrigen, destinoCompleto, overwrite: false);

        var dto = new ResultadoRespaldoDto(
            RutaArchivo: destinoCompleto,
            VersionEsquema: "net10-efcore-sqlite-v1",
            FechaUtc: DateTime.UtcNow);

        return ResultadoOperacion<ResultadoRespaldoDto>.Ok(dto);
    }

    public async Task<ResultadoOperacion> RestaurarRespaldoAsync(
        string rutaArchivoCandidato,
        AutorizacionAdminRequest autorizacion)
    {
        if (string.IsNullOrWhiteSpace(rutaArchivoCandidato))
        {
            return ResultadoOperacion.Fallo(
                CodigosErrorPos.Validacion,
                "Debe indicar el archivo de respaldo a restaurar.");
        }

        var validacionAdmin = await AutorizacionAdminHelper.VerificarAdminAsync(_contexto, autorizacion);
        if (!validacionAdmin.Exitoso)
        {
            return ResultadoOperacion.Fallo(
                validacionAdmin.Error!.Codigo,
                validacionAdmin.Error.Mensaje);
        }

        string origenCompleto = Path.GetFullPath(rutaArchivoCandidato.Trim());
        if (!File.Exists(origenCompleto))
        {
            return ResultadoOperacion.Fallo(
                CodigosErrorPos.NoEncontrado,
                "El archivo de respaldo candidato no existe.");
        }

        string? rutaBdDestino = ObtenerRutaBaseDatos();
        if (string.IsNullOrWhiteSpace(rutaBdDestino))
        {
            return ResultadoOperacion.Fallo(
                CodigosErrorPos.ConflictoRespaldo,
                "No se pudo determinar la ruta de la base de datos activa.");
        }

        await _contexto.Database.CloseConnectionAsync();
        File.Copy(origenCompleto, rutaBdDestino, overwrite: true);

        return ResultadoOperacion.Ok();
    }

    private string? ObtenerRutaBaseDatos()
    {
        string? connectionString = _contexto.Database.GetConnectionString();
        if (string.IsNullOrWhiteSpace(connectionString))
            return null;

        foreach (var parte in connectionString.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = parte.Split('=', 2);
            if (kv.Length == 2 &&
                (kv[0].Trim().Equals("Data Source", StringComparison.OrdinalIgnoreCase) ||
                 kv[0].Trim().Equals("Filename", StringComparison.OrdinalIgnoreCase)))
            {
                string ruta = kv[1].Trim();
                if (ruta.Equals(":memory:", StringComparison.OrdinalIgnoreCase))
                    return null;
                return Path.GetFullPath(ruta);
            }
        }

        return null;
    }
}