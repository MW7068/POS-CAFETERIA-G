using System;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using PosCafeteria.Dominio;
using PosCafeteria.Dominio.Contratos;
using PosCafeteria.Infraestructura.Persistencia;

namespace PosCafeteria.Infraestructura.Servicios;

public sealed class InventarioServicio : IInventarioServicio
{
    private readonly CafeteriaDbContext _contexto;

    public InventarioServicio(CafeteriaDbContext contexto)
    {
        _contexto = contexto ?? throw new ArgumentNullException(nameof(contexto));
    }

    public async Task<ResultadoOperacion> RegistrarMovimientoStockAsync(MovimientoStockRequest request)
    {
        if (request is null ||
            request.ProductoId <= 0 ||
            request.Cantidad <= 0 ||
            string.IsNullOrWhiteSpace(request.TipoMovimiento) ||
            string.IsNullOrWhiteSpace(request.Motivo) ||
            request.AdminUsuarioId <= 0)
        {
            return ResultadoOperacion.Fallo(CodigosErrorPos.Validacion, "Datos del movimiento de inventario inválidos.");
        }

        var admin = await _contexto.Usuarios
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == request.AdminUsuarioId);

        if (admin is null || !admin.Activo)
            return ResultadoOperacion.Fallo(CodigosErrorPos.NoAutorizado, "Administrador no encontrado o inactivo.");

        if (admin.Rol != RolUsuario.Administrador)
            return ResultadoOperacion.Fallo(CodigosErrorPos.PermisoInsuficiente, "Solo un Administrador puede registrar movimientos manuales de inventario.");

        TipoMovimientoStock tipo = request.TipoMovimiento.Trim().ToUpperInvariant() switch
        {
            "ENTRADA" or "ENTRADAPRODUCTO" => TipoMovimientoStock.EntradaProducto,
            "SALIDA" or "SALIDAPRODUCTO" => TipoMovimientoStock.SalidaProducto,
            _ => throw new ArgumentException("Tipo de movimiento de stock inválido.", nameof(request.TipoMovimiento))
        };

        var producto = await _contexto.Productos.FirstOrDefaultAsync(p => p.Id == request.ProductoId);
        if (producto is null)
            return ResultadoOperacion.Fallo(CodigosErrorPos.NoEncontrado, "El producto indicado no existe.");

        try
        {
            if (tipo == TipoMovimientoStock.EntradaProducto)
                producto.ReponerStock(request.Cantidad);
            else
                producto.DescontarStock(request.Cantidad);
        }
        catch (InvalidOperationException ex)
        {
            return ResultadoOperacion.Fallo(CodigosErrorPos.StockInsuficiente, ex.Message);
        }

        var movimiento = MovimientoStock.Crear(
            productoId: producto.Id,
            usuarioId: admin.Id,
            tipo: tipo,
            cantidad: request.Cantidad,
            motivo: request.Motivo);

        _contexto.MovimientosStock.Add(movimiento);
        await _contexto.SaveChangesAsync();

        return ResultadoOperacion.Ok();
    }
}