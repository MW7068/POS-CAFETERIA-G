using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using PosCafeteria.Dominio;
using PosCafeteria.Dominio.Contratos;
using PosCafeteria.Infraestructura.Persistencia;

namespace PosCafeteria.Infraestructura.Servicios;

public sealed class ComprobanteServicio : IComprobanteServicio
{
    private readonly CafeteriaDbContext _contexto;

    public ComprobanteServicio(CafeteriaDbContext contexto)
    {
        _contexto = contexto ?? throw new ArgumentNullException(nameof(contexto));
    }

    public async Task<ResultadoOperacion<ComprobanteDto>> ObtenerComprobanteAsync(int ventaId)
    {
        if (ventaId <= 0)
        {
            return ResultadoOperacion<ComprobanteDto>.Fallo(
                CodigosErrorPos.Validacion,
                "Identificador de venta inválido.");
        }

        var venta = await _contexto.Ventas
            .Include(v => v.Detalles)
            .FirstOrDefaultAsync(v => v.Id == ventaId);

        if (venta is null)
        {
            return ResultadoOperacion<ComprobanteDto>.Fallo(
                CodigosErrorPos.NoEncontrado,
                "La venta indicada no existe.");
        }

        if (venta.Estado != EstadoVenta.Confirmada && venta.Estado != EstadoVenta.Anulada)
        {
            return ResultadoOperacion<ComprobanteDto>.Fallo(
                CodigosErrorPos.EstadoInvalido,
                "Solo se puede emitir o consultar comprobante de ventas confirmadas o anuladas.");
        }

        var pago = await _contexto.Pagos
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.VentaId == venta.Id);

        if (pago is null)
        {
            return ResultadoOperacion<ComprobanteDto>.Fallo(
                CodigosErrorPos.NoEncontrado,
                "No se encontró el registro de pago de la venta.");
        }

        string? clienteNombre = null;
        if (venta.ClienteId.HasValue)
        {
            clienteNombre = await _contexto.Clientes
                .AsNoTracking()
                .Where(c => c.Id == venta.ClienteId.Value)
                .Select(c => c.Nombre)
                .FirstOrDefaultAsync();
        }

        int siguienteNumero = await _contexto.Ventas
            .AsNoTracking()
            .CountAsync(v => v.Estado == EstadoVenta.Confirmada || v.Estado == EstadoVenta.Anulada);
        if (siguienteNumero <= 0)
            siguienteNumero = 1;

        var comprobante = Comprobante.Emitir(venta, pago, "INT-001", siguienteNumero, clienteNombre);

        string resumen = $"{comprobante.NumeroFormateado} | Cliente: {comprobante.ClienteNombre} | Items: {venta.Detalles.Sum(d => d.Cantidad)} | Total: {comprobante.Total:0.00}";

        var dto = new ComprobanteDto(
            ComprobanteId: comprobante.Idcomprobante,
            Serie: comprobante.Serie,
            Numero: comprobante.Numero,
            RotuloLegal: Comprobante.Leyenda,
            FechaEmisionUtc: comprobante.FechaEmisionUtc,
            Estado: venta.Estado.ToString(),
            Total: comprobante.Total,
            ContenidoResumen: resumen);

        return ResultadoOperacion<ComprobanteDto>.Ok(dto);
    }
}