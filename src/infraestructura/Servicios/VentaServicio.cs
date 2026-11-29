using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using PosCafeteria.Dominio;
using PosCafeteria.Dominio.Contratos;
using PosCafeteria.Infraestructura.Persistencia;

namespace PosCafeteria.Infraestructura.Servicios;

public sealed class VentaServicio : IVentaServicio
{
    private readonly CafeteriaDbContext _contexto;
    private readonly AutenticacionServicio _autenticacion;

    public VentaServicio(CafeteriaDbContext contexto, AutenticacionServicio autenticacion)
    {
        _contexto = contexto ?? throw new ArgumentNullException(nameof(contexto));
        _autenticacion = autenticacion ?? throw new ArgumentNullException(nameof(autenticacion));
    }

    public async Task<ResultadoOperacion<BorradorDto>> GuardarBorradorAsync(GuardarBorradorRequest request)
    {
        if (request is null || request.UsuarioId <= 0 || request.Lineas is null || request.Lineas.Count == 0)
        {
            return ResultadoOperacion<BorradorDto>.Fallo(
                CodigosErrorPos.Validacion,
                "Debe indicar usuario y al menos una línea en el borrador.");
        }

        Venta? venta = null;
        if (request.BorradorId.HasValue && request.BorradorId.Value > 0)
        {
            venta = await _contexto.Ventas
                .Include(v => v.Detalles)
                .FirstOrDefaultAsync(v => v.Id == request.BorradorId.Value);

            if (venta is null)
            {
                return ResultadoOperacion<BorradorDto>.Fallo(
                    CodigosErrorPos.NoEncontrado,
                    "El borrador indicado no existe.");
            }

            if (venta.Estado != EstadoVenta.Borrador)
            {
                return ResultadoOperacion<BorradorDto>.Fallo(
                    CodigosErrorPos.EstadoInvalido,
                    "Solo se pueden modificar ventas en estado borrador.");
            }

            foreach (var detalleExistente in venta.Detalles.ToList())
            {
                venta.QuitarDetalle(detalleExistente.ProductoId, detalleExistente.Observacion);
            }
        }
        else
        {
            venta = new Venta(
                request.UsuarioId,
                request.EsParaLlevar ? ModalidadVenta.ParaLlevar : ModalidadVenta.Local);
            _contexto.Ventas.Add(venta);
        }

        venta.ConfigurarModalidad(request.EsParaLlevar ? ModalidadVenta.ParaLlevar : ModalidadVenta.Local);
        venta.AsignarCliente(request.ClienteId);

        var productoIds = request.Lineas.Select(l => l.ProductoId).Distinct().ToList();
        var productos = await _contexto.Productos
            .Where(p => productoIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id);

        foreach (var linea in request.Lineas)
        {
            if (linea.Cantidad <= 0 || !productos.TryGetValue(linea.ProductoId, out var producto))
            {
                return ResultadoOperacion<BorradorDto>.Fallo(
                    CodigosErrorPos.Validacion,
                    $"Línea inválida para el producto #{linea.ProductoId}.");
            }

            if (!producto.Activo)
            {
                return ResultadoOperacion<BorradorDto>.Fallo(
                    CodigosErrorPos.EstadoInvalido,
                    $"El producto '{producto.Nombre}' está inactivo.");
            }

            string? obs = string.IsNullOrWhiteSpace(linea.Observaciones)
                ? request.ObservacionesGenerales
                : linea.Observaciones;

            venta.AgregarProducto(producto, linea.Cantidad, obs);
        }

        await _contexto.SaveChangesAsync();

        string? clienteNombre = null;
        if (venta.ClienteId.HasValue)
        {
            clienteNombre = await _contexto.Clientes
                .AsNoTracking()
                .Where(c => c.Id == venta.ClienteId.Value)
                .Select(c => c.Nombre)
                .FirstOrDefaultAsync();
        }

        return ResultadoOperacion<BorradorDto>.Ok(MapearBorrador(venta, clienteNombre, productos));
    }

    public async Task<ResultadoOperacion<IReadOnlyList<BorradorDto>>> ObtenerBorradoresAsync(int usuarioId)
    {
        if (usuarioId <= 0)
        {
            return ResultadoOperacion<IReadOnlyList<BorradorDto>>.Fallo(
                CodigosErrorPos.Validacion,
                "Usuario inválido.");
        }

        var borradores = await _contexto.Ventas
            .AsNoTracking()
            .Include(v => v.Detalles)
            .Where(v => v.UsuarioId == usuarioId && v.Estado == EstadoVenta.Borrador)
            .OrderByDescending(v => v.Fecha)
            .ToListAsync();

        var productoIds = borradores.SelectMany(b => b.Detalles.Select(d => d.ProductoId)).Distinct().ToList();
        var productos = await _contexto.Productos
            .AsNoTracking()
            .Where(p => productoIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id);

        var resultado = borradores
            .Select(b => MapearBorrador(b, null, productos))
            .ToList();

        return ResultadoOperacion<IReadOnlyList<BorradorDto>>.Ok(resultado);
    }

    public async Task<ResultadoOperacion<VentaConfirmadaDto>> ConfirmarVentaAsync(ConfirmarVentaRequest request)
    {
        if (request is null ||
            request.IdentificadorOperacion == Guid.Empty ||
            request.BorradorId <= 0 ||
            request.UsuarioId <= 0 ||
            request.TurnoId <= 0 ||
            request.Cobro is null ||
            request.Cobro.Propina < 0m ||
            request.Cobro.DescuentoPorcentaje < 0m ||
            request.Cobro.DescuentoPorcentaje > 100m)
        {
            return ResultadoOperacion<VentaConfirmadaDto>.Fallo(
                CodigosErrorPos.Validacion,
                "Datos de confirmación de venta inválidos.");
        }

        string opId = request.IdentificadorOperacion.ToString();
        bool yaExiste = await _contexto.Ventas
            .AsNoTracking()
            .AnyAsync(v => v.IdentificadorOperacion == opId);

        if (yaExiste)
        {
            return ResultadoOperacion<VentaConfirmadaDto>.Fallo(
                CodigosErrorPos.OperacionDuplicada,
                "La operación de confirmación ya fue registrada.");
        }

        var caja = await _contexto.Cajas.FirstOrDefaultAsync(c => c.Id == request.TurnoId);
        if (caja is null || caja.Estado != EstadoCaja.Abierta)
        {
            return ResultadoOperacion<VentaConfirmadaDto>.Fallo(
                CodigosErrorPos.TurnoCerradoOInexistente,
                "El turno de caja no existe o está cerrado.");
        }

        var venta = await _contexto.Ventas
            .Include(v => v.Detalles)
            .FirstOrDefaultAsync(v => v.Id == request.BorradorId);

        if (venta is null)
        {
            return ResultadoOperacion<VentaConfirmadaDto>.Fallo(
                CodigosErrorPos.NoEncontrado,
                "El borrador de venta no existe.");
        }

        if (venta.Estado != EstadoVenta.Borrador || venta.Detalles.Count == 0)
        {
            return ResultadoOperacion<VentaConfirmadaDto>.Fallo(
                CodigosErrorPos.EstadoInvalido,
                "La venta no está en estado borrador o no tiene detalles.");
        }

        MetodoPago metodoPago = request.Cobro.MetodoPago.Trim().ToUpperInvariant() switch
        {
            "EFECTIVO" => MetodoPago.Efectivo,
            "YAPEPLIN" or "YAPE" or "PLIN" => MetodoPago.YapePlin,
            "TARJETA" => MetodoPago.Tarjeta,
            "SINCOBROAUTORIZADO" or "SIN_COBRO_AUTORIZADO" => MetodoPago.SinCobroAutorizado,
            _ => throw new ArgumentException("Método de pago inválido.")
        };

        venta.AplicarDescuento(request.Cobro.DescuentoPorcentaje);
        decimal consumoNeto = metodoPago == MetodoPago.SinCobroAutorizado ? 0m : venta.Total;
        decimal propina = metodoPago == MetodoPago.SinCobroAutorizado
            ? 0m
            : decimal.Round(request.Cobro.Propina, 2, MidpointRounding.AwayFromZero);

        bool requiereAutorizacion = request.Cobro.DescuentoPorcentaje > 0m || metodoPago == MetodoPago.SinCobroAutorizado;
        RolUsuario rolAutorizador = RolUsuario.Cajero;

        if (requiereAutorizacion)
        {
            decimal? valorEsperado = metodoPago == MetodoPago.SinCobroAutorizado
                ? venta.Total
                : request.Cobro.DescuentoPorcentaje;

            var validacionAuth = _autenticacion.ValidarYConsumirAutorizacion(
                request.Autorizacion,
                tipoOperacionEsperado: metodoPago == MetodoPago.SinCobroAutorizado ? "SIN_COBRO" : "DESCUENTO_VENTA",
                referenciaOperacionEsperada: venta.Id.ToString(),
                importeEsperado: valorEsperado);

            if (!validacionAuth.Exitoso)
            {
                return ResultadoOperacion<VentaConfirmadaDto>.Fallo(
                    validacionAuth.Error!.Codigo,
                    validacionAuth.Error.Mensaje);
            }

            rolAutorizador = RolUsuario.Administrador;
        }

        await using var tx = await _contexto.Database.BeginTransactionAsync();

        foreach (var detalle in venta.Detalles)
        {
            var producto = await _contexto.Productos.FirstOrDefaultAsync(p => p.Id == detalle.ProductoId);
            if (producto is null || !producto.Activo)
            {
                return ResultadoOperacion<VentaConfirmadaDto>.Fallo(
                    CodigosErrorPos.NoEncontrado,
                    $"Producto #{detalle.ProductoId} no disponible.");
            }

            try
            {
                producto.DescontarStock(detalle.Cantidad);
            }
            catch (InvalidOperationException ex)
            {
                return ResultadoOperacion<VentaConfirmadaDto>.Fallo(
                    CodigosErrorPos.StockInsuficiente,
                    ex.Message);
            }

            _contexto.MovimientosStock.Add(
                MovimientoStock.Crear(
                    productoId: producto.Id,
                    usuarioId: request.UsuarioId,
                    tipo: TipoMovimientoStock.SalidaProducto,
                    cantidad: detalle.Cantidad,
                    motivo: $"Venta confirmada (op {opId})",
                    ventaId: venta.Id));
        }

        venta.Confirmar(opId, caja.Id);
        await _contexto.SaveChangesAsync();

        Pago pago;
        try
        {
            pago = metodoPago switch
            {
                MetodoPago.Efectivo => Pago.RegistrarEfectivo(
                    venta.Id, caja.Id, request.UsuarioId, consumoNeto, propina, request.Cobro.MontoRecibido),
                MetodoPago.YapePlin or MetodoPago.Tarjeta => Pago.RegistrarDigital(
                    venta.Id, caja.Id, request.UsuarioId, metodoPago, consumoNeto, propina, request.Cobro.ConfirmacionDigitalManual),
                MetodoPago.SinCobroAutorizado => Pago.RegistrarSinCobro(
                    venta.Id, caja.Id, request.UsuarioId, rolAutorizador),
                _ => throw new InvalidOperationException("Método de pago no soportado.")
            };
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or UnauthorizedAccessException)
        {
            await tx.RollbackAsync();
            return ResultadoOperacion<VentaConfirmadaDto>.Fallo(CodigosErrorPos.Validacion, ex.Message);
        }

        _contexto.Pagos.Add(pago);

        if (metodoPago == MetodoPago.Efectivo && pago.MontoTotal > 0m)
        {
            _contexto.MovimientosCaja.Add(
                CajaMovimiento.Crear(
                    cajaId: caja.Id,
                    usuarioId: request.UsuarioId,
                    tipo: TipoMovimientoCaja.Ingreso,
                    origen: OrigenMovimientoCaja.Venta,
                    metodoPago: MetodoPago.Efectivo,
                    monto: pago.MontoTotal,
                    concepto: $"Cobro en efectivo venta #{venta.Id}",
                    ventaId: venta.Id));
        }

        await _contexto.SaveChangesAsync();
        await tx.CommitAsync();

        decimal totalPagado = pago.MontoTotal;
        decimal vuelto = pago.Vuelto;

        var dto = new VentaConfirmadaDto(
            VentaId: venta.Id,
            SerieNumeroComprobante: $"INT-001-{venta.Id:D6}",
            ConsumoNeto: consumoNeto,
            BaseInformativa: consumoNeto,
            ImpuestoInformativo: 0m,
            Propina: propina,
            TotalPagado: totalPagado,
            Vuelto: vuelto);

        return ResultadoOperacion<VentaConfirmadaDto>.Ok(dto);
    }

    private static BorradorDto MapearBorrador(
        Venta venta,
        string? clienteNombre,
        IReadOnlyDictionary<int, Producto> productos)
    {
        var lineas = venta.Detalles.Select(d =>
        {
            string nombre = productos.TryGetValue(d.ProductoId, out var p)
                ? p.Nombre
                : $"Producto #{d.ProductoId}";
            return new LineaBorradorDto(
                ProductoId: d.ProductoId,
                NombreProducto: nombre,
                Cantidad: d.Cantidad,
                PrecioAplicado: d.PrecioUnitario,
                Importe: d.Subtotal,
                Observaciones: d.Observacion);
        }).ToList();

        return new BorradorDto(
            Id: venta.Id,
            ClienteId: venta.ClienteId,
            ClienteNombre: clienteNombre,
            EsParaLlevar: venta.Modalidad == ModalidadVenta.ParaLlevar,
            ObservacionesGenerales: lineas.FirstOrDefault()?.Observaciones,
            ConsumoBruto: venta.SubtotalBruto,
            Lineas: lineas,
            FechaActualizacionUtc: venta.Fecha);
    }
}