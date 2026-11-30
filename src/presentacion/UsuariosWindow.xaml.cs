using System.ComponentModel;
using System.Windows;
using PosCafeteria.Dominio;
using PosCafeteria.Dominio.Contratos;

namespace CafeDeMamaOliPOS;

public partial class UsuariosWindow : Window
{
    private readonly IUsuariosLocalServicio _servicio;
    private readonly SesionUsuarioDto _sesion;
    private bool _ocupado;
    public UsuariosWindow(IUsuariosLocalServicio servicio, SesionUsuarioDto sesion)
    {
        _servicio = servicio; _sesion = sesion;
        InitializeComponent();
        RolCombo.ItemsSource = Enum.GetValues<RolUsuario>();
        RolCombo.SelectedItem = RolUsuario.Cajero;
        Loaded += async (_, _) => await EjecutarAsync(null);
    }
    private async Task EjecutarAsync(Func<Task<ResultadoOperacion>>? accion)
    {
        if (_ocupado) return;
        _ocupado = true; Formulario.IsEnabled = UsuariosGrid.IsEnabled = false;
        try
        {
            EstadoText.Text = "";
            if (accion != null)
            {
                var resultado = await accion();
                EstadoText.Text = resultado.Exitoso ? "Operación registrada en SQLite." : resultado.Error?.Mensaje ?? "Operación rechazada.";
            }
            var lista = await _servicio.ListarAsync(_sesion);
            UsuariosGrid.ItemsSource = lista.Exitoso ? lista.Valor : null;
            if (!lista.Exitoso) EstadoText.Text = lista.Error?.Mensaje ?? "No se pudo consultar.";
        }
        catch (Exception) { EstadoText.Text = "No se pudo completar la operación. Actualice antes de reintentar."; }
        finally { _ocupado = false; Formulario.IsEnabled = UsuariosGrid.IsEnabled = true; }
    }
    private (string Nueva, string Admin) LeerClaves()
    {
        var claves = (NuevaClave.Password, ClaveAdmin.Password);
        NuevaClave.Clear(); ClaveAdmin.Clear(); return claves;
    }
    private async void Crear_Click(object sender, RoutedEventArgs e)
    {
        var claves = LeerClaves(); var nombre = NombreText.Text;
        if (RolCombo.SelectedItem is not RolUsuario rol) return;
        await EjecutarAsync(() => _servicio.CrearAsync(nombre, rol, claves.Nueva, claves.Admin, _sesion));
    }
    private async void Estado_Click(object sender, RoutedEventArgs e)
    {
        if (UsuariosGrid.SelectedItem is not UsuarioLocalVista u) { EstadoText.Text = "Seleccione una cuenta."; return; }
        var claves = LeerClaves();
        if (MessageBox.Show($"¿{(u.Activo ? "Desactivar" : "Activar")} la cuenta {u.NombreUsuario}?", "Confirmar", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        await EjecutarAsync(() => _servicio.CambiarEstadoAsync(u.Id, !u.Activo, claves.Admin, _sesion));
    }
    private async void Clave_Click(object sender, RoutedEventArgs e)
    {
        if (UsuariosGrid.SelectedItem is not UsuarioLocalVista u) { EstadoText.Text = "Seleccione una cuenta."; return; }
        var claves = LeerClaves();
        if (MessageBox.Show($"¿Restablecer la contraseña de {u.NombreUsuario}?", "Confirmar", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        await EjecutarAsync(() => _servicio.RestablecerClaveAsync(u.Id, claves.Nueva, claves.Admin, _sesion));
    }
    private async void Actualizar_Click(object sender, RoutedEventArgs e) => await EjecutarAsync(null);
    private void Cerrar_Click(object sender, RoutedEventArgs e) { if (!_ocupado) Close(); }
    protected override void OnClosing(CancelEventArgs e) { if (_ocupado) e.Cancel = true; base.OnClosing(e); }
}
