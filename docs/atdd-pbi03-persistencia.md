# ATDD - PBI-03 Persistencia SQLite

## Información general

- Issue: #3
- Rama: feature/pbi-03-persistencia-sqlite
- Responsable: Infraestructura y persistencia
- Herramientas: xUnit, EF Core y SQLite
- Línea base: 38 pruebas aprobadas, 0 fallidas.

## Escenarios de aceptación

### ATDD-01: Persistir categoría y producto

Dado que existe la categoría Bebidas
Cuando se registra Agua con precio de S/ 3.00
Entonces se recupera el producto con su categoría
Y conserva su identificador y precio
Y su stock inicial es cero.

### ATDD-02: Actualizar producto

Dado que existe un producto registrado
Cuando se modifica su nombre y precio
Entonces los nuevos datos permanecen guardados
Después de cerrar y abrir la base de datos.

### ATDD-03: Desactivar y reactivar producto

Dado que existe un producto activo
Cuando se desactiva
Entonces su estado queda guardado
Y su registro no se elimina
Cuando se reactiva
Entonces recupera su estado activo.

### ATDD-04: Desactivar categoría

Dado que existe una categoría con productos
Cuando se desactiva la categoría
Entonces sus productos permanecen registrados
Y se conservan sus relaciones.

### ATDD-05: Categoría inexistente

Dado un identificador de categoría inexistente
Cuando se intenta guardar un producto asociado
Entonces SQLite rechaza la operación
Y no se guarda el producto.

### ATDD-06: Eliminar categoría referenciada

Dado que existe una categoría asociada a productos
Cuando se intenta eliminar la categoría
Entonces SQLite rechaza la eliminación
Y conserva los registros existentes.

## Cobertura previa

- Conservación del precio histórico.
- Migración y protección de datos históricos.
- Persistencia después de cerrar la conexión.
- Activación de claves foráneas.
## Resultados de las pruebas ATDD

| ID | Escenario | Resultado |
|---|---|---|
| ATDD-01 | Persistir categoria y producto | Aprobado |
| ATDD-02 | Actualizar producto | Aprobado |
| ATDD-03 | Desactivar y reactivar producto | Aprobado |
| ATDD-04 | Desactivar categoria | Aprobado |
| ATDD-05 | Categoria inexistente | Aprobado |
| ATDD-06 | Eliminar categoria referenciada | Aprobado |

## Evidencias de ejecución

| Entorno | Pruebas | Aprobadas | Fallidas |
|---|---:|---:|---:|
| ATDD local | 6 | 6 | 0 |
| .NET local | 44 | 44 | 0 |
| Docker | 44 | 44 | 0 |

### Comandos ejecutados

- dotnet test --filter "FullyQualifiedName~Pbi03PersistenciaATDDTests"
- dotnet test
- docker compose --profile pruebas build
- docker compose --profile pruebas run --rm pruebas

### Conclusión

Se implementaron seis pruebas ATDD correspondientes
a la persistencia SQLite del PBI-03.

Las 38 pruebas anteriores se conservan, obteniendo
un total de 44 pruebas aprobadas tanto en el entorno
local como en Docker.

No se modificaron las entidades del dominio, las
migraciones existentes ni las pruebas anteriores.

La aceptación integral del PBI-03 y la validación
en GitHub Actions quedan pendientes de revisión.
