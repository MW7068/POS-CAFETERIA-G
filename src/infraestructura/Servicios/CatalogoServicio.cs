using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using PosCafeteria.Dominio.Contratos;
using PosCafeteria.Infraestructura.Persistencia;

namespace PosCafeteria.Infraestructura.Servicios;

public sealed class CatalogoServicio : ICatalogoServicio
{
    private readonly CafeteriaDbContext _contexto;

    public CatalogoServicio(CafeteriaDbContext contexto)
    {
        _contexto = contexto ?? throw new ArgumentNullException(nameof(contexto));
    }

    public async Task<ResultadoOperacion<IReadOnlyList<ProductoCatalogoDto>>> ConsultarCatalogoAsync(
        FiltroCatalogoRequest filtro)
    {
        filtro ??= new FiltroCatalogoRequest(null, null, true);

        var queryProductos = _contexto.Productos.AsNoTracking().AsQueryable();

        if (filtro.SoloActivos)
        {
            queryProductos = queryProductos.Where(p => p.Activo);
        }

        if (filtro.CategoriaId.HasValue && filtro.CategoriaId.Value > 0)
        {
            queryProductos = queryProductos.Where(p => p.CategoriaId == filtro.CategoriaId.Value);
        }

        if (!string.IsNullOrWhiteSpace(filtro.TextoBusqueda))
        {
            string texto = filtro.TextoBusqueda.Trim().ToLowerInvariant();
            queryProductos = queryProductos.Where(p => p.Nombre.ToLower().Contains(texto));
        }

        var categorias = await _contexto.Categorias
            .AsNoTracking()
            .ToDictionaryAsync(c => c.Id, c => c.Nombre);

        var productos = await queryProductos
            .OrderBy(p => p.Nombre)
            .ToListAsync();

        var resultado = productos.Select(p =>
        {
            int catId = p.CategoriaId ?? 0;
            string catNombre = p.CategoriaId.HasValue && categorias.TryGetValue(p.CategoriaId.Value, out var nombre)
                ? nombre
                : "General";

            return new ProductoCatalogoDto(
                Id: p.Id,
                Nombre: p.Nombre,
                CategoriaId: catId,
                CategoriaNombre: catNombre,
                PrecioFinal: p.Precio,
                Stock: p.Stock,
                Activo: p.Activo,
                Icono: null);
        }).ToList();

        return ResultadoOperacion<IReadOnlyList<ProductoCatalogoDto>>.Ok(resultado);
    }
}