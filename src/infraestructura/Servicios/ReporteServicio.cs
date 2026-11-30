using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using PosCafeteria.Dominio;
using PosCafeteria.Dominio.Contratos;
using PosCafeteria.Infraestructura.Persistencia;

namespace PosCafeteria.Infraestructura.Servicios;

public sealed class ReporteServicio : IReporteServicio
{
    private readonly CafeteriaDbContext _contexto;

    public ReporteServicio(CafeteriaDbContext contexto)
    {
        _contexto = contexto ?? throw new ArgumentNullException(nameof(contexto));
    }

    public async Task<ResultadoOperacion<ReporteNegocioDto>> ConsultarReporteAsync(FiltroReporteRequest filtro)
    {
        if (filtro is null || filtro.FechaFinLocal < filtro.FechaInicioLocal)
        {
            return ResultadoOperacion<ReporteNegocioDto>.Fallo(
                CodigosErrorPos.Validacion,
                "El rango de fechas del reporte es inválido.");
        }

        DateTime inicioUtc = ConvertirLocalAUfc(filtro.FechaInicioLocal);
        DateTime finUtc = ConvertirLocalAUfc(filtro.FechaFinLocal);

        var ventasQuery = _contexto.Ventas
            .AsNoTracking()
            .Include(v => v.Detalles)
            .Where(v => v.Fecha >= inicioUtc && v.Fecha <= finUtc);

        if (filtro.TurnoId.HasValue && filtro.TurnoId.Value > 0)
        {
            ventasQuery = ventasQuery.Where(v => v.CajaId == filtro.TurnoId.Value);
        }

        if (filtro.ClienteId.HasValue && filtro.ClienteId.Value > 0)
        {
            ventasQuery = ventasQuery.Where(v => v.ClienteId == filtro.ClienteId.Value);
        }

        var ventas = await ventasQuery.ToListAsync();
        var ventaIds = ventas.Select(v => v.Id).ToList();

        var pagos = await _contexto.Pagos
            .AsNoTracking()
            .Where(p => ventaIds.Contains(p.VentaId))
            .ToListAsync();

        if (!string.IsNullOrWhiteSpace(filtro.MetodoPago))
        {
            string metodoBuscado = filtro.MetodoPago.Trim().ToUpperInvariant();
            pagos = pagos.Where(p => p.Metodo.ToString().ToUpperInvariant() == metodoBuscado).ToList();
            var idsConMetodo = pagos.Select(p => p.VentaId).ToHashSet();
            ventas = ventas.Where(v => idsConMetodo.Contains(v.Id)).ToList();
        }

        var confirmadas = ventas.Where(v => v.Estado == EstadoVenta.Confirmada).ToList();
        var anuladas = ventas.Where(v => v.Estado == EstadoVenta.Anulada).ToList();

        decimal brutoConfirmado = decimal.Round(
            confirmadas.Sum(v => v.SubtotalBruto), 2, MidpointRounding.AwayFromZero);

        decimal reembolsos = decimal.Round(
            anuladas.Sum(v => v.Total), 2, MidpointRounding.AwayFromZero);

        decimal netoConfirmado = decimal.Round(
            confirmadas.Sum(v => v.Total), 2, MidpointRounding.AwayFromZero);

        decimal neto = decimal.Round(
            netoConfirmado - reembolsos, 2, MidpointRounding.AwayFromZero);

        var idsConfirmadas = confirmadas.Select(v => v.Id).ToHashSet();
        decimal propinas = decimal.Round(
            pagos.Where(p => idsConfirmadas.Contains(p.VentaId)).Sum(p => p.MontoPropina),
            2,
            MidpointRounding.AwayFromZero);

        var porMetodoPago = pagos
            .Where(p => idsConfirmadas.Contains(p.VentaId))
            .GroupBy(p => p.Metodo.ToString())
            .Select(g => new ResumenMetodoPagoDto(
                MetodoPago: g.Key,
                CantidadOperaciones: g.Count(),
                TotalRecaudado: decimal.Round(g.Sum(x => x.MontoTotal), 2, MidpointRounding.AwayFromZero)))
            .OrderByDescending(x => x.TotalRecaudado)
            .ToList();

        var productosMasVendidos = confirmadas
            .SelectMany(v => v.Detalles)
            .GroupBy(d => new { d.ProductoId, d.NombreProducto })
            .Select(g => new ProductoMasVendidoDto(
                ProductoId: g.Key.ProductoId,
                NombreProducto: g.Key.NombreProducto,
                UnidadesVendidas: g.Sum(d => d.Cantidad),
                ImporteTotal: decimal.Round(g.Sum(d => d.Subtotal), 2, MidpointRounding.AwayFromZero)))
            .OrderByDescending(x => x.UnidadesVendidas)
            .ThenByDescending(x => x.ImporteTotal)
            .Take(10)
            .ToList();

        var reporte = new ReporteNegocioDto(
            BrutoConfirmado: brutoConfirmado,
            Reembolsos: reembolsos,
            Neto: neto,
            Propinas: propinas,
            CantidadVentas: confirmadas.Count,
            PorMetodoPago: porMetodoPago,
            ProductosMasVendidos: productosMasVendidos);

        return ResultadoOperacion<ReporteNegocioDto>.Ok(reporte);
    }

    private static DateTime ConvertirLocalAUfc(DateTime fechaLocal)
    {
        if (fechaLocal.Kind == DateTimeKind.Utc)
            return fechaLocal;

        var especificada = DateTime.SpecifyKind(fechaLocal, DateTimeKind.Local);
        return especificada.ToUniversalTime();
    }
}