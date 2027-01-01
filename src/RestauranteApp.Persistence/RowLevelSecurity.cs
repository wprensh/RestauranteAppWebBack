namespace RestauranteApp.Persistence;

internal static class RowLevelSecurity
{
    /// <summary>Tablas de la migración Inicial. Las nuevas se activan en su propia migración; no se agregan aquí.</summary>
    public static readonly string[] Tables =
    [
        "users", "refresh_tokens", "categories", "products", "zones", "dining_tables",
        "orders", "order_items", "kitchen_tickets", "ticket_counters"
    ];

    public static string Enable(string table) => $"""
        ALTER TABLE {table} ENABLE ROW LEVEL SECURITY;
        CREATE POLICY tenant_isolation ON {table}
            USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
            WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
        """;
}
