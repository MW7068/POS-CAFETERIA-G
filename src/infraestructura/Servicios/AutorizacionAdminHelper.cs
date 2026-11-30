using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using PosCafeteria.Dominio;
using PosCafeteria.Dominio.Contratos;
using PosCafeteria.Infraestructura.Persistencia;

namespace PosCafeteria.Infraestructura.Servicios;

internal static class AutorizacionAdminHelper
{
    internal static async Task<ResultadoOperacion<Usuario>> VerificarAdminAsync(
        CafeteriaDbContext contexto,
        AutorizacionAdminRequest? autorizacion)
    {
        if (autorizacion is null ||
            string.IsNullOrWhiteSpace(autorizacion.UsuarioAdmin) ||
            string.IsNullOrWhiteSpace(autorizacion.ClaveAdmin) ||
            string.IsNullOrWhiteSpace(autorizacion.Motivo))
        {
            return ResultadoOperacion<Usuario>.Fallo(
                CodigosErrorPos.Validacion,
                "Debe indicar usuario administrador, contraseña y motivo.");
        }

        string usuarioNormalizado = autorizacion.UsuarioAdmin.Trim().ToLowerInvariant();
        var admin = await contexto.Usuarios
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.NombreUsuario == usuarioNormalizado);

        if (admin is null || !admin.Activo || !admin.VerificarPassword(autorizacion.ClaveAdmin))
        {
            return ResultadoOperacion<Usuario>.Fallo(
                CodigosErrorPos.NoAutorizado,
                "Credenciales administrativas inválidas o usuario inactivo.");
        }

        if (admin.Rol != RolUsuario.Administrador)
        {
            return ResultadoOperacion<Usuario>.Fallo(
                CodigosErrorPos.PermisoInsuficiente,
                "El usuario no tiene rol de Administrador.");
        }

        return ResultadoOperacion<Usuario>.Ok(admin);
    }
}