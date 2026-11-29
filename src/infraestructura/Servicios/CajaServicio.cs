using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using PosCafeteria.Dominio;
using PosCafeteria.Dominio.Contratos;
using PosCafeteria.Infraestructura.Persistencia;

namespace PosCafeteria.Infraestructura.Servicios;

public sealed class CajaServicio : ICajaServicio
{
    private readonly CafeteriaDbContext _contexto;
    private readonly AutenticacionServicio _autenticacion;
    private readonly ConcurrentDictionary<Guid, bool> _anulacionesProcesadas = new();

    public CajaServicio(CafeteriaDbContext contexto, AutenticacionServicio autenticacion)
    {
        _contexto = contexto ?? throw new ArgumentNullException(nameof(contexto));
        _autenticacion = autenticacion ?? throw new ArgumentNullException(nameof(autenticacion));
    }

    public async Task<ResultadoOperacion<int>> AbrirTurnoAsync(AbrirTurnoRequest request)
    {
        if (request is null || request.UsuarioId <= 0 || request.MontoApertura < 0m)
        {
            return ResultadoOperacion<int>.Fallo(
                CodigosErrorPos.Validacion,
                "Datos de apertura inválidos.");
        }

        bool yaExisteAbierta = await _contexto.Cajas
            .AnyAsync(c => c.Estado == EstadoCaja.Abierta);

        if (yaExisteAbierta)
        {
            return ResultadoOperacion<int>.Fallo(
                CodigosErrorPos.TurnoYaAbierto,
                "Ya existe un turno de caja abierto.");
        }

        var caja = Caja.Abrir(request.UsuarioId, request.MontoApertura);
        _contexto.Cajas.Add(caja);
        await _contexto.SaveChangesAsync();

        return ResultadoOperacion<int>.Ok(caja.Id);
    }

    public async Task<ResultadoOperacion> RegistrarMovimientoCajaAsync(RegistrarMovimientoCajaRequest request)
    {
        if (request is null || request.TurnoId <= 0 || request.UsuarioId <= 0 || request.Monto <= 0m || string.IsNullOrWhiteSpace(request.Motivo))
        {
            return ResultadoOperacion.Fallo(
                CodigosErrorPos.Validacion,
                "Datos del movimiento de caja inválidos.");
        }

        var caja = await _contexto.Cajas.FirstOrDefaultAsync(c => c.Id == request.TurnoId);
        if (caja is null || caja.Estado != EstadoCaja.Abierta)
        {
            return ResultadoOperacion.Fallo(
                CodigosErrorPos.TurnoCerradoOInexistente,
                "El turno de caja no existe o no está abierto.");
        }

        TipoMovimientoCaja tipo = request.TipoMovimiento.Trim().ToUpperInvariant() switch
        {
            "INGRESO" => TipoMovimientoCaja.Ingreso,
            "EGRESO" => TipoMovimientoCaja.Egreso,
            _ => throw new ArgumentException("Tipo de movimiento de caja inválido.")
        };

        OrigenMovimientoCaja origen = tipo == TipoMovimientoCaja.Ingreso
            ? OrigenMovimientoCaja.IngresoManual
            : OrigenMovimientoCaja.Gasto;

        var movimiento = CajaMovimiento.Crear(
            cajaId: caja.Id,
            usuarioId: request.UsuarioId,
            tipo: tipo,
            origen: origen,
            metodoPago: MetodoPago.Efectivo,
            monto: request.Monto,
            concepto: request.Motivo,
            observacion: request.Motivo);

        _contexto.MovimientosCaja.Add(movimiento);
        await _contexto.SaveChangesAsync();

        return ResultadoOperacion.Ok();
    }

    public async Task<ResultadoOperacion<ResumenCierreDto>> CerrarTurnoAsync(CerrarTurnoRequest request)
    {
        if (request is null || request.TurnoId <= 0 || request.UsuarioId <= 0 || request.EfectivoContado < 0m)
        {
            return ResultadoOperacion<ResumenCierreDto>.Fallo(
                CodigosErrorPos.Validacion,
                "Datos de cierre inválidos.");
        }

        var caja = await _contexto.Cajas.FirstOrDefaultAsync(c => c.Id == request.TurnoId);
        if (caja is null)
        {
            return ResultadoOperacion<ResumenCierreDto>.Fallo(
                CodigosErrorPos.TurnoCerradoOInexistente,
                "El turno de caja no existe.");
        }

        if (caja.Estado == EstadoCaja.Cerrada)
        {
            return ResultadoOperacion<ResumenCierreDto>.Fallo(
                CodigosErrorPos.EstadoInvalido,
                "El turno de caja ya se encuentra cerrado.");
        }

        var movimientos = await _contexto.MovimientosCaja
            .AsNoTracking()
            .Where(m => m.CajaId == caja.Id)
            .ToListAsync();

        decimal totalDigitalFueraGaveta = await _contexto.Pagos
            .AsNoTracking()
            .Where(p => p.CajaId == caja.Id &&
                        (p.Metodo == MetodoPago.YapePlin || p.Metodo == MetodoPago.Tarjeta))
            .SumAsync(p => p.MontoTotal);

        caja.Cerrar(request.EfectivoContado, movimientos);
        await _contexto.SaveChangesAsync();

        var resumen = new ResumenCierreDto(
            TurnoId: caja.Id,
            EfectivoEsperado: caja.TotalEsperado ?? 0m,
            EfectivoContado: caja.MontoContado ?? 0m,
            Diferencia: caja.Diferencia ?? 0m,
            TotalDigitalFueraGaveta: decimal.Round(totalDigitalFueraGaveta, 2, MidpointRounding.AwayFromZero),
            FechaCierreUtc: caja.FechaCierreUtc ?? DateTime.UtcNow);

        return ResultadoOperacion<ResumenCierreDto>.Ok(resumen);
    }

    public async Task<ResultadoOperacion> AnularVentaAsync(AnularVentaRequest request)
    {
        if (request is null || request.IdentificadorOperacion == Guid.Empty || request.VentaId <= 0 || request.TurnoActualId <= 0)
        {
            return ResultadoOperacion.Fallo(
                CodigosErrorPos.Validacion,
                "Datos de anulación inválidos.");
        }

        if (!_anulacionesProcesadas.TryAdd(request.IdentificadorOperacion, true))
        {
            return ResultadoOperacion.Fallo(
                CodigosErrorPos.OperacionDuplicada,
                "Esta anulación ya fue procesada anteriormente.");
        }

        var cajaActual = await _contexto.Cajas.FirstOrDefaultAsync(c => c.Id == request.TurnoActualId);
        if (cajaActual is null || cajaActual.Estado != EstadoCaja.Abierta)
        {
            return ResultadoOperacion.Fallo(
                CodigosErrorPos.TurnoCerradoOInexistente,
                "El turno actual no existe o está cerrado.");
        }

        var venta = await _contexto.Ventas
            .Include(v => v.Detalles)
            .FirstOrDefaultAsync(v => v.Id == request.VentaId);

        if (venta is null)
        {
            return ResultadoOperacion.Fallo(
                CodigosErrorPos.NoEncontrado,
                "La venta indicada no existe.");
        }

        if (venta.Estado != EstadoVenta.Confirmada)
        {
            return ResultadoOperacion.Fallo(
                CodigosErrorPos.EstadoInvalido,
                "Solo se pueden anular ventas confirmadas.");
        }

        var validacionAuth = _autenticacion.ValidarYConsumirAutorizacion(
            request.Autorizacion,
            tipoOperacionEsperado: "ANULAR_VENTA",
            referenciaOperacionEsperada: venta.Id.ToString(),
            importeEsperado: venta.Total);

        if (!validacionAuth.Exitoso)
        {
            return validacionAuth;
        }

        var pago = await _contexto.Pagos
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.VentaId == venta.Id);

        if (pago is not null &&
            (pago.Metodo == MetodoPago.YapePlin || pago.Metodo == MetodoPago.Tarjeta) &&
            !request.ReembolsoExternoVerificado)
        {
            return ResultadoOperacion.Fallo(
                CodigosErrorPos.EstadoInvalido,
                "Debe verificar el reembolso externo antes de anular una venta pagada por medio digital.");
        }

        await using var tx = await _contexto.Database.BeginTransactionAsync();

        venta.Anular();

        foreach (var detalle in venta.Detalles)
        {
            var producto = await _contexto.Productos.FirstOrDefaultAsync(p => p.Id == detalle.ProductoId);
            if (producto is not null)
            {
                producto.ReponerStock(detalle.Cantidad);
                _contexto.MovimientosStock.Add(
                    MovimientoStock.Crear(
                        productoId: producto.Id,
                        usuarioId: request.Autorizacion.AdminUsuarioId,
                        tipo: TipoMovimientoStock.EntradaProducto,
                        cantidad: detalle.Cantidad,
                        motivo: $"Anulación venta #{venta.Id}",
                        ventaId: venta.Id));
            }
        }

        if (pago is not null && pago.Metodo == MetodoPago.Efectivo && pago.MontoTotal > 0m)
        {
            _contexto.MovimientosCaja.Add(
                CajaMovimiento.Crear(
                    cajaId: cajaActual.Id,
                    usuarioId: request.Autorizacion.AdminUsuarioId,
                    tipo: TipoMovimientoCaja.Egreso,
                    origen: OrigenMovimientoCaja.Reembolso,
                    metodoPago: MetodoPago.Efectivo,
                    monto: pago.MontoTotal,
                    concepto: $"Reembolso por anulación de venta #{venta.Id}",
                    ventaId: venta.Id));
        }

        await _contexto.SaveChangesAsync();
        await tx.CommitAsync();

        return ResultadoOperacion.Ok();
    }
}