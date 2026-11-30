using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using PosCafeteria.Dominio;
using PosCafeteria.Dominio.Contratos;
using PosCafeteria.Infraestructura.Persistencia;

namespace PosCafeteria.Infraestructura.Servicios;

// Adaptación del flujo de VentaServicio de la rama de servicios al modelo EF vigente.
// Un contexto y una transacción por cobro; nunca escribe ventas.json.
public sealed class CobroLocalSqliteServicio : ICobroLocalServicio
{
    private readonly string _ruta;
    private readonly AutenticacionServicio _auth;
    public CobroLocalSqliteServicio(string ruta, AutenticacionServicio auth) { _ruta = ruta; _auth = auth; }

    private static ResultadoOperacion<VentaConfirmadaDto> Fallo(string codigo, string mensaje) =>
        ResultadoOperacion<VentaConfirmadaDto>.Fallo(codigo, mensaje);

    public async Task<ResultadoOperacion<VentaConfirmadaDto>> ConfirmarCobroLocalAsync(CobroLocalRequest r, SesionUsuarioDto sesion)
    {
        if (!_auth.SesionActiva(sesion)) return Fallo(CodigosErrorPos.NoAutorizado, "Sesión no vigente.");
        if (r is null || r.OperacionId == Guid.Empty || r.TurnoId <= 0 || r.Lineas is null || r.Lineas.Count == 0 || r.Cobro is null ||
            r.Lineas.Any(l => l.ProductoId <= 0 || l.Cantidad <= 0 || l.PrecioMostrado <= 0) ||
            r.Lineas.Select(l => l.ProductoId).Distinct().Count() != r.Lineas.Count ||
            r.Cobro.DescuentoPorcentaje != 0 || r.Cobro.Propina != 0 || r.TotalMostrado <= 0 ||
            r.Cobro.MontoRecibido < 0 || decimal.Round(r.Cobro.MontoRecibido, 2) != r.Cobro.MontoRecibido)
            return Fallo(CodigosErrorPos.Validacion, "Cobro inválido. Esta fase no admite descuentos ni propinas.");
        MetodoPago? metodo = r.Cobro.MetodoPago switch
        {
            "Efectivo" => MetodoPago.Efectivo,
            "Yape / Plin" => MetodoPago.YapePlin,
            "Tarjeta" => MetodoPago.Tarjeta,
            _ => null
        };
        if (metodo is null) return Fallo(CodigosErrorPos.Validacion, "Método no admitido.");
        await using var ctx = ConexionSqlite.CrearContexto(_ruta);
        try
        {
            await using var tx = await ctx.Database.BeginTransactionAsync();
            if (!await ctx.Usuarios.AnyAsync(u => u.Id == sesion.UsuarioId && u.Activo && (u.Rol == RolUsuario.Cajero || u.Rol == RolUsuario.Administrador)))
                return Fallo(CodigosErrorPos.NoAutorizado, "Usuario no activo.");
            string op = r.OperacionId.ToString();
            if (await ctx.Ventas.AnyAsync(v => v.IdentificadorOperacion == op))
                return Fallo(CodigosErrorPos.OperacionDuplicada, "La operación ya existe. No vuelva a cobrar; consulte el comprobante en SQLite.");
            var abiertas = await ctx.Cajas.Where(c => c.Estado == EstadoCaja.Abierta).Take(2).ToListAsync();
            if (abiertas.Count != 1 || abiertas[0].Id != r.TurnoId)
                return Fallo(CodigosErrorPos.TurnoCerradoOInexistente, "No hay un turno de caja válido.");
            Venta venta;
            if (r.BorradorId.HasValue)
            {
                var borrador = await ctx.Ventas.Include(v => v.Detalles).SingleOrDefaultAsync(v => v.Id == r.BorradorId.Value && v.UsuarioId == sesion.UsuarioId && v.Estado == EstadoVenta.Borrador && !EF.Property<bool>(v, "EsHistorica"));
                if (borrador is null) return Fallo(CodigosErrorPos.NoEncontrado, "El pedido ya no está disponible.");
                if (borrador.ClienteId != r.ClienteId || borrador.Descuento != 0 || borrador.Modalidad != (r.ParaLlevar ? ModalidadVenta.ParaLlevar : ModalidadVenta.Local) || borrador.Detalles.Count != r.Lineas.Count ||
                    !r.Lineas.All(l => borrador.Detalles.Any(d => d.ProductoId == l.ProductoId && d.Cantidad == l.Cantidad && d.PrecioUnitario == l.PrecioMostrado && d.Observacion == null)))
                    return Fallo(CodigosErrorPos.Validacion, "Guarde los cambios del pedido antes de cobrar.");
                venta = borrador;
            }
            else venta = new Venta(sesion.UsuarioId, r.ParaLlevar ? ModalidadVenta.ParaLlevar : ModalidadVenta.Local);
            string? nombre = null;
            if (r.ClienteId.HasValue)
            {
                var cliente = await ctx.Clientes.FindAsync(r.ClienteId.Value);
                if (cliente is null) return Fallo(CodigosErrorPos.NoEncontrado, "Cliente no encontrado.");
                venta.AsignarCliente(cliente.Id);
                nombre = cliente.Nombre;
            }
            else if (r.ParaLlevar) return Fallo(CodigosErrorPos.Validacion, "Registre el cliente antes de cobrar un pedido para llevar.");
            var ids = r.Lineas.Select(l => l.ProductoId).ToArray();
            var productos = await ctx.Productos.Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id);
            foreach (var l in r.Lineas)
            {
                if (!productos.TryGetValue(l.ProductoId, out var p) || !p.Activo)
                    return Fallo(CodigosErrorPos.NoEncontrado, "Producto no disponible.");
                if (p.Precio != l.PrecioMostrado) return Fallo(CodigosErrorPos.Validacion, "El precio cambió. Actualice el carrito antes de cobrar.");
                if (p.Stock < l.Cantidad) return Fallo(CodigosErrorPos.StockInsuficiente, $"Stock insuficiente: {p.Nombre}.");
                if (!r.BorradorId.HasValue) venta.AgregarProducto(p, l.Cantidad);
            }
            if (venta.Total != r.TotalMostrado) return Fallo(CodigosErrorPos.Validacion, "El total cambió. Revise el carrito.");
            if (metodo == MetodoPago.Efectivo ? r.Cobro.MontoRecibido < venta.Total :
                r.Cobro.MontoRecibido != venta.Total || !r.Cobro.ConfirmacionDigitalManual)
                return Fallo(CodigosErrorPos.Validacion, "Efectivo insuficiente o pago digital no exacto/no confirmado.");
            venta.Confirmar(op, r.TurnoId);
            if (!r.BorradorId.HasValue) ctx.Ventas.Add(venta);
            await ctx.SaveChangesAsync();
            var pago = metodo == MetodoPago.Efectivo
                ? Pago.RegistrarEfectivo(venta.Id, r.TurnoId, sesion.UsuarioId, venta.Total, 0m, r.Cobro.MontoRecibido)
                : Pago.RegistrarDigital(venta.Id, r.TurnoId, sesion.UsuarioId, metodo.Value, venta.Total, 0m, true);
            ctx.Pagos.Add(pago);
            foreach (var l in r.Lineas)
            {
                productos[l.ProductoId].DescontarStock(l.Cantidad);
                ctx.MovimientosStock.Add(MovimientoStock.Crear(l.ProductoId, sesion.UsuarioId,
                    TipoMovimientoStock.SalidaProducto, l.Cantidad, $"Venta #{venta.Id}", venta.Id));
            }
            if (metodo == MetodoPago.Efectivo)
                ctx.MovimientosCaja.Add(CajaMovimiento.Crear(r.TurnoId, sesion.UsuarioId,
                    TipoMovimientoCaja.Ingreso, OrigenMovimientoCaja.Venta, MetodoPago.Efectivo,
                    pago.MontoTotal, $"Cobro venta #{venta.Id}", venta.Id));
            const string serie = "INT-001";
            int numero = checked((await ctx.Comprobantes.Where(c => c.Serie == serie).MaxAsync(c => (int?)c.Numero) ?? 0) + 1);
            var comprobante = Comprobante.Emitir(venta, pago, serie, numero, nombre);
            ctx.Comprobantes.Add(comprobante);
            await ctx.SaveChangesAsync();
            decimal baseInfo = decimal.Round(venta.Total / 1.18m, 2, MidpointRounding.AwayFromZero);
            var resultado = new VentaConfirmadaDto(venta.Id, comprobante.NumeroFormateado, venta.Total,
                baseInfo, venta.Total - baseInfo, 0m, pago.MontoTotal, pago.Vuelto);
            await tx.CommitAsync();
            return ResultadoOperacion<VentaConfirmadaDto>.Ok(resultado);
        }
        catch (Exception ex) when (ex is DbUpdateException or SqliteException or InvalidOperationException or ArgumentException or OverflowException)
        {
            // La transacción no confirmada se revierte al salir; el contexto se desecha.
            return Fallo(CodigosErrorPos.EstadoInvalido, "No se pudo confirmar el cobro. Compruebe si existe la operación antes de reintentar.");
        }
    }
}
