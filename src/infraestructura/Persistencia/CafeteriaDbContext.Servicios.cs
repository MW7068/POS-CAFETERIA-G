using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using PosCafeteria.Dominio;

namespace PosCafeteria.Infraestructura.Persistencia;

public partial class CafeteriaDbContext
{
    public DbSet<Categoria> Categorias => Set<Categoria>();
    public DbSet<Cliente> Clientes => Set<Cliente>();
    public DbSet<Usuario> Usuarios => Set<Usuario>();
    public DbSet<MovimientoStock> MovimientosStock => Set<MovimientoStock>();
    public DbSet<Negocio> Negocios => Set<Negocio>();
    public DbSet<Pago> Pagos => Set<Pago>();
    public DbSet<Caja> Cajas => Set<Caja>();
    public DbSet<CajaMovimiento> MovimientosCaja => Set<CajaMovimiento>();

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        optionsBuilder.ConfigureWarnings(w =>
            w.Ignore(RelationalEventId.PendingModelChangesWarning));
        optionsBuilder.AddInterceptors(new EsquemaProductosCompatibilidadInterceptor());
    }

    private sealed class EsquemaProductosCompatibilidadInterceptor : DbCommandInterceptor
    {
        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result)
        {
            AsegurarCompatibilidadEsquema(command.Connection, command.Transaction);
            return base.ReaderExecuting(command, eventData, result);
        }

        public override InterceptionResult<int> NonQueryExecuting(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result)
        {
            AsegurarCompatibilidadEsquema(command.Connection, command.Transaction);
            return base.NonQueryExecuting(command, eventData, result);
        }

        private static void AsegurarCompatibilidadEsquema(DbConnection? connection, DbTransaction? transaction)
        {
            if (connection is null || connection.State != ConnectionState.Open)
                return;

            AsegurarColumnasEnTabla(
                connection,
                transaction,
                "Productos",
                ("Activo", "ALTER TABLE Productos ADD COLUMN Activo INTEGER NOT NULL DEFAULT 1;"),
                ("CategoriaId", "ALTER TABLE Productos ADD COLUMN CategoriaId INTEGER NULL;"),
                ("StockMinimo", "ALTER TABLE Productos ADD COLUMN StockMinimo INTEGER NOT NULL DEFAULT 0;"));

            AsegurarColumnasEnTabla(
                connection,
                transaction,
                "Ventas",
                ("CajaId", "ALTER TABLE Ventas ADD COLUMN CajaId INTEGER NULL;"),
                ("ClienteId", "ALTER TABLE Ventas ADD COLUMN ClienteId INTEGER NULL;"),
                ("Descuento", "ALTER TABLE Ventas ADD COLUMN Descuento NUMERIC NOT NULL DEFAULT 0;"),
                ("Estado", "ALTER TABLE Ventas ADD COLUMN Estado INTEGER NOT NULL DEFAULT 0;"),
                ("IdentificadorOperacion", "ALTER TABLE Ventas ADD COLUMN IdentificadorOperacion TEXT NULL;"),
                ("Modalidad", "ALTER TABLE Ventas ADD COLUMN Modalidad INTEGER NOT NULL DEFAULT 0;"),
                ("NumeroMesa", "ALTER TABLE Ventas ADD COLUMN NumeroMesa TEXT NULL;"),
                ("UsuarioId", "ALTER TABLE Ventas ADD COLUMN UsuarioId INTEGER NULL;"));

            AsegurarColumnasEnTabla(
                connection,
                transaction,
                "DetallesVenta",
                ("NombreProducto", "ALTER TABLE DetallesVenta ADD COLUMN NombreProducto TEXT NOT NULL DEFAULT '';"),
                ("Observacion", "ALTER TABLE DetallesVenta ADD COLUMN Observacion TEXT NULL;"));
        }

        private static void AsegurarColumnasEnTabla(
            DbConnection connection,
            DbTransaction? transaction,
            string nombreTabla,
            params (string Columna, string SqlAlter)[] columnas)
        {
            using var cmdCheck = connection.CreateCommand();
            cmdCheck.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name=@tabla LIMIT 1;";
            cmdCheck.Transaction = transaction;
            var param = cmdCheck.CreateParameter();
            param.ParameterName = "@tabla";
            param.Value = nombreTabla;
            cmdCheck.Parameters.Add(param);

            if (cmdCheck.ExecuteScalar() is null)
                return;

            var existentes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var cmdInfo = connection.CreateCommand())
            {
                cmdInfo.CommandText = $"PRAGMA table_info({nombreTabla});";
                cmdInfo.Transaction = transaction;
                using var reader = cmdInfo.ExecuteReader();
                while (reader.Read())
                {
                    var col = reader["name"]?.ToString();
                    if (!string.IsNullOrWhiteSpace(col))
                        existentes.Add(col);
                }
            }

            foreach (var (columna, sqlAlter) in columnas)
            {
                if (!existentes.Contains(columna))
                {
                    using var cmd = connection.CreateCommand();
                    cmd.CommandText = sqlAlter;
                    cmd.Transaction = transaction;
                    cmd.ExecuteNonQuery();
                }
            }
        }
    }
}