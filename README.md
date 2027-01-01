# RestauranteApp · API

SaaS multitenant para restaurantes: .NET 9, EF Core 9 y PostgreSQL.
El frontend está en [RestauranteAppWebFront](https://github.com/wprensh/RestauranteAppWebFront).

## Desarrollo

```bash
docker compose up -d                        # PostgreSQL con el rol restaurante_app
ASPNETCORE_URLS=http://localhost:8080 ASPNETCORE_ENVIRONMENT=Development \
  dotnet run --no-launch-profile --project src/RestauranteApp.Api
dotnet test                                 # usa la misma base local
```

Las migraciones se aplican al iniciar. En desarrollo, OpenAPI está en `/openapi/v1.json`.

## Capas

| Proyecto | Contenido |
|---|---|
| `Domain` | Entidades y reglas del pedido. No depende de nada |
| `Application` | Casos de uso (CQRS propio), validaciones e interfaces |
| `Persistence` | EF Core, migraciones y RLS |
| `Infrastructure` | JWT, contraseñas y SignalR |
| `Api` | Endpoints, resolución del restaurante y límites |

## Aislamiento entre restaurantes

1. El restaurante sale del JWT. Si `X-Tenant-ID` o el subdominio piden otro, se responde 403.
2. EF Core filtra toda consulta por `tenant_id` y lo sella al guardar.
3. PostgreSQL repite el filtro con Row-Level Security, usando `app.tenant_id` en cada conexión.

La API trabaja con `restaurante_app`, un rol que no puede saltarse RLS, y no arranca si recibe uno que sí pueda.

**Al agregar una tabla con `tenant_id`**, su migración debe ejecutar `RowLevelSecurity.Enable("tabla")`. Una prueba
falla si se olvida.

## Migraciones

`dotnet ef migrations add Nombre -p src/RestauranteApp.Persistence -s src/RestauranteApp.Persistence`,
o sube una rama `migracion/Nombre` y GitHub Actions la genera allí.

## Variables de entorno

| Variable | Uso |
|---|---|
| `ConnectionStrings__Default` | Rol `restaurante_app`. En Neon, la conexión **directa**, no la `-pooler` |
| `ConnectionStrings__Migrations` | Rol dueño, solo para migraciones |
| `Jwt__SigningKey` | Clave aleatoria de 32 caracteres o más |
| `Cors__Origins` | Dirección del frontend, para SignalR |
| `Tenancy__BaseDomain` | Opcional: resuelve `codigo.midominio.com` |

Nunca guardes sus valores en el repositorio: es público.

> .NET 9 terminó su soporte el 10 de noviembre de 2026. Conviene planear el paso a .NET 10.
