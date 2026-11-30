using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace PosCafeteria.Dominio.Contratos;

// Extensión transitoria para el carrito WPF todavía en memoria.
// No sustituye IVentaServicio ni cambia el esquema de persistencia.
public sealed record LineaCobroLocal(int ProductoId, int Cantidad, decimal PrecioMostrado);
public sealed record CobroLocalRequest(Guid OperacionId, int TurnoId, int? ClienteId,
    bool ParaLlevar, IReadOnlyList<LineaCobroLocal> Lineas, decimal TotalMostrado, DatosCobroRequest Cobro, int? BorradorId = null);
public interface ICobroLocalServicio
{
    Task<ResultadoOperacion<VentaConfirmadaDto>> ConfirmarCobroLocalAsync(CobroLocalRequest request, SesionUsuarioDto sesion);
}
