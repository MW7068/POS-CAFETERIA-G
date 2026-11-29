using System;
using System.Windows;
using CafeDeMamaOliPOS;
using Microsoft.EntityFrameworkCore;
using PosCafeteria.Infraestructura.Persistencia;
using PosCafeteria.Infraestructura.Servicios;

namespace PosCafeteria.Presentacion;

public partial class App : Application
{
    private CafeteriaDbContext? _contexto;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            // Se conserva la ruta y las migraciones de Alexander.
            _contexto = ConexionSqlite.CrearContexto();
            _contexto.Database.Migrate();
            var autenticacion = new AutenticacionServicio(_contexto);
            var inventario = new InventarioServicio(_contexto, autenticacion);
            MainWindow = new MainWindow(autenticacion, inventario);
            MainWindow.Show();
        }
        catch (Exception ex)
        {
            MessageBox.Show("No se pudo iniciar SQLite.\n" + ex.Message,
                "Inicio del POS", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _contexto?.Dispose();
        base.OnExit(e);
    }
}
