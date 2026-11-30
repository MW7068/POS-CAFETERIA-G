using System;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using PosCafeteria.Dominio;
using PosCafeteria.Dominio.Contratos;
using PosCafeteria.Infraestructura.Persistencia;

namespace PosCafeteria.Infraestructura.Servicios;

public sealed class ClienteServicio : IClienteServicio
{
    private readonly CafeteriaDbContext _contexto;

    public ClienteServicio(CafeteriaDbContext contexto)
    {
        _contexto = contexto ?? throw new ArgumentNullException(nameof(contexto));
    }

    public async Task<ResultadoOperacion<ClienteDto>> GestionarClienteAsync(GestionarClienteRequest request)
    {
        if (request is null ||
            string.IsNullOrWhiteSpace(request.Nombre) ||
            string.IsNullOrWhiteSpace(request.TipoDocumento))
        {
            return ResultadoOperacion<ClienteDto>.Fallo(
                CodigosErrorPos.Validacion,
                "El nombre y tipo de documento del cliente son obligatorios.");
        }

        TipoDocumentoCliente tipoDoc = request.TipoDocumento.Trim().ToUpperInvariant() switch
        {
            "DNI" or "Dni" => TipoDocumentoCliente.Dni,
            "RUC" or "Ruc" => TipoDocumentoCliente.Ruc,
            "NINGUNO" or "Ninguno" or "" => TipoDocumentoCliente.Ninguno,
            _ => throw new ArgumentException("Tipo de documento inválido.", nameof(request.TipoDocumento))
        };

        string numeroDoc = (request.NumeroDocumento ?? string.Empty).Trim();
        string? telefono = string.IsNullOrWhiteSpace(request.Telefono) ? null : request.Telefono.Trim();

        Cliente cliente;
        try
        {
            cliente = new Cliente(request.Nombre, tipoDoc, numeroDoc, telefono);
        }
        catch (ArgumentException ex)
        {
            return ResultadoOperacion<ClienteDto>.Fallo(CodigosErrorPos.Validacion, ex.Message);
        }

        if (request.ClienteId.HasValue && request.ClienteId.Value > 0)
        {
            var existente = await _contexto.Clientes.FirstOrDefaultAsync(c => c.Id == request.ClienteId.Value);
            if (existente is null)
            {
                return ResultadoOperacion<ClienteDto>.Fallo(
                    CodigosErrorPos.NoEncontrado,
                    "El cliente indicado no existe.");
            }

            existente.Nombre = cliente.Nombre;
            existente.TipoDocumento = cliente.TipoDocumento;
            existente.NumeroDocumento = cliente.NumeroDocumento;
            existente.Telefono = cliente.Telefono;
            cliente = existente;
        }
        else
        {
            _contexto.Clientes.Add(cliente);
        }

        await _contexto.SaveChangesAsync();

        var dto = new ClienteDto(
            Id: cliente.Id,
            TipoDocumento: cliente.TipoDocumento.ToString(),
            NumeroDocumento: cliente.NumeroDocumento,
            Nombre: cliente.Nombre,
            Telefono: cliente.Telefono,
            Direccion: null,
            Email: null);

        return ResultadoOperacion<ClienteDto>.Ok(dto);
    }
}