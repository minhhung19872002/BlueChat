using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ChatSearch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // unaccent() is only STABLE (its dictionary could change), so an index needs an IMMUTABLE wrapper that names
            // the dictionary explicitly. Folds case and accents, e.g. "Đặng" → "dang".
            migrationBuilder.Sql("""
                CREATE FUNCTION chat.bc_fold(value text) RETURNS text
                LANGUAGE sql IMMUTABLE PARALLEL SAFE STRICT
                AS $$ SELECT lower(public.unaccent('public.unaccent'::regdictionary, value)) $$;
                """);
            migrationBuilder.Sql("CREATE INDEX ix_messages_body_fold_trgm ON chat.messages USING gin (chat.bc_fold(body_text) gin_trgm_ops);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX chat.ix_messages_body_fold_trgm;");
            migrationBuilder.Sql("DROP FUNCTION chat.bc_fold(text);");
        }
    }
}
