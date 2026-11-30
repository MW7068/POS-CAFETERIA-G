using System.Linq;
using Microsoft.EntityFrameworkCore;
using PosCafeteria.Infraestructura.Persistencia;
using Xunit;

namespace PosCafeteria.Tests;

public class CatalogoDemostracionTests
{
    [Fact]
    public void CargarDemo_CreaProductosConPreciosYStockIniciales()
    {
        using var contexto = ConexionSqlite.CrearContexto(
            ":memory:",
            cargarDemo: true);

        contexto.Database.OpenConnection();
        contexto.Database.Migrate();
        CatalogoDemostracion.Cargar(contexto);

        var productos = contexto.Productos
            .AsNoTracking()
            .OrderBy(p => p.Id)
            .ToList();

        Assert.Equal(2, productos.Count);

        var primero = productos[0];
        var segundo = productos[1];

        Assert.True(primero.Id > 0);
        Assert.True(segundo.Id > 0);

        Assert.Equal(5.00m, primero.Precio);
        Assert.Equal(0, primero.Stock);

        Assert.Equal(8.00m, segundo.Precio);
        Assert.Equal(0, segundo.Stock);
    }

    [Fact]
    public void RepetirCarga_NoDuplicaNiSobrescribeProductosExistentes()
    {
        using var contexto = ConexionSqlite.CrearContexto(
            ":memory:",
            cargarDemo: true);

        contexto.Database.OpenConnection();
        contexto.Database.Migrate();
        CatalogoDemostracion.Cargar(contexto);

        var primero = contexto.Productos
            .OrderBy(p => p.Id)
            .First();
        var primeroId = primero.Id;

        primero.Precio = 6.00m;
        primero.Stock = 17;
        contexto.SaveChanges();

        contexto.ChangeTracker.Clear();

        CatalogoDemostracion.Cargar(contexto);

        var productos = contexto.Productos
            .AsNoTracking()
            .OrderBy(p => p.Id)
            .ToList();
        var recuperado = productos.Single(p => p.Id == primeroId);

        Assert.Equal(2, productos.Count);
        Assert.Equal(primeroId, recuperado.Id);
        Assert.Equal(6.00m, recuperado.Precio);
        Assert.Equal(17, recuperado.Stock);
    }
}