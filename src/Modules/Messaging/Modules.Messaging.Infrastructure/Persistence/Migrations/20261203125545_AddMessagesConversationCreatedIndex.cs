using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Messaging.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Spec 2026-12-03 (rendimiento de <c>/reports/summary</c>), D-1, D-2, E-2 y F-1: <c>IX_messages_conversation_created</c> sobre
    /// <c>messaging.messages</c>. Sólo crea ese índice: no toca datos, columnas ni otros índices. El owner autorizó el <c>DROP INDEX</c> de ese
    /// índice y de su copia <c>_invalid</c>, y de nada más.
    /// <para>
    /// <b>CONCURRENTLY, nunca <c>CREATE INDEX</c> normal:</b> la tabla recibe todo el tráfico de los webhooks, y un índice normal bloquea sus
    /// escrituras mientras se construye. No corre dentro de una transacción ni en un lote de varias sentencias, por eso cada sentencia va en su
    /// propio <c>Sql</c> con <c>suppressTransaction</c>. Espera a toda transacción que tenga una instantánea más vieja. La del candado de arranque
    /// no la retiene sólo porque <c>StartupLock</c> la suelta a propósito (E-1), y quien espera el candado tampoco. <b>Un pod con el código
    /// anterior a ese cambio sí</b>: si espera en <c>pg_advisory_xact_lock</c> mientras esta migración crea el índice, se traban los dos.
    /// </para>
    /// <para>
    /// <b>Repetible.</b> Si el owner ya lo creó a mano (D-2 b), está válido y no se hace nada. Si un <c>CONCURRENTLY</c> anterior falló a medias,
    /// quedó con <c>indisvalid = false</c> y <c>IF NOT EXISTS</c> lo daría por creado: se renombra (no bloquea escrituras), se crea el bueno y se
    /// suelta el inválido.
    /// </para>
    /// <para>
    /// <b>Si todavía se está construyendo, falla con <c>55006</c> sin tocarlo.</b> Es el del owner, o el que siguió en Postgres después de que el
    /// <c>startupProbe</c> matara al pod, y también se ve inválido. El pod se reinicia (con la espera creciente de Kubernetes) hasta que esa
    /// construcción termina, y entonces lo encuentra válido. El bucle acaba solo porque ningún reinicio la toca. Esperar aquí no lo evita: el
    /// <c>startupProbe</c> mataría igual al pod a los 180 s. Y apartar un índice a medio construir sí sería un bucle sin fin.
    /// </para>
    /// Su tiempo de espera lo pone <c>MessagingDatabaseInitializer</c>.
    /// </summary>
    public partial class AddMessagesConversationCreatedIndex : Migration
    {
        internal const string Id = "20261203125545_AddMessagesConversationCreatedIndex";

        private const string Index = MessagingDbContext.ConversationCreatedIndex;

        private const string Invalid = Index + "_invalid";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Quien construye un índice CONCURRENTLY tiene SHARE UPDATE EXCLUSIVE sobre la tabla todo el tiempo. Un autovacuum también: en ese
            // caso, raro y sólo con un inválido presente, el arranque falla y se reintenta cuando el autovacuum termine.
            migrationBuilder.Sql(
                $$"""
                DO $$
                BEGIN
                    IF EXISTS (
                        SELECT 1 FROM pg_index i
                        JOIN pg_class c ON c.oid = i.indexrelid
                        JOIN pg_namespace n ON n.oid = c.relnamespace
                        WHERE n.nspname = 'messaging' AND (c.relname = '{{Invalid}}' OR (c.relname = '{{Index}}' AND NOT i.indisvalid)))
                        AND EXISTS (
                        SELECT 1 FROM pg_locks l
                        WHERE l.locktype = 'relation' AND l.relation = 'messaging.messages'::regclass AND l.mode = 'ShareUpdateExclusiveLock'
                          AND l.database = (SELECT d.oid FROM pg_database d WHERE d.datname = current_database()))
                    THEN
                        RAISE EXCEPTION '{{Index}} is still being built by another session; retry when it finishes' USING ERRCODE = 'object_in_use';
                    END IF;
                END
                $$;
                """,
                suppressTransaction: true);

            // Un apartado de una corrida anterior que murió antes de soltarlo.
            migrationBuilder.Sql($"""DROP INDEX CONCURRENTLY IF EXISTS messaging."{Invalid}";""", suppressTransaction: true);

            migrationBuilder.Sql(
                $$"""
                DO $$
                BEGIN
                    IF EXISTS (
                        SELECT 1 FROM pg_index i
                        JOIN pg_class c ON c.oid = i.indexrelid
                        JOIN pg_namespace n ON n.oid = c.relnamespace
                        WHERE n.nspname = 'messaging' AND c.relname = '{{Index}}' AND NOT i.indisvalid)
                    THEN
                        ALTER INDEX messaging."{{Index}}" RENAME TO "{{Invalid}}";
                    END IF;
                END
                $$;
                """,
                suppressTransaction: true);

            migrationBuilder.Sql(
                $"""CREATE INDEX CONCURRENTLY IF NOT EXISTS "{Index}" ON messaging.messages (conversation_id, created_at);""",
                suppressTransaction: true);

            migrationBuilder.Sql($"""DROP INDEX CONCURRENTLY IF EXISTS messaging."{Invalid}";""", suppressTransaction: true);

            // Otra construcción pudo aparecer después de la guarda y fallar mientras el CREATE esperaba: IF NOT EXISTS se salta sobre su índice
            // inválido. Sin esto, la migración quedaría aplicada sin índice útil y nadie lo reconstruiría.
            migrationBuilder.Sql(
                $$"""
                DO $$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM pg_index i
                        JOIN pg_class c ON c.oid = i.indexrelid
                        JOIN pg_namespace n ON n.oid = c.relnamespace
                        WHERE n.nspname = 'messaging' AND c.relname = '{{Index}}' AND i.indisvalid)
                    THEN
                        RAISE EXCEPTION '{{Index}} is missing or invalid; the next startup rebuilds it' USING ERRCODE = 'object_in_use';
                    END IF;
                END
                $$;
                """,
                suppressTransaction: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql($"""DROP INDEX CONCURRENTLY IF EXISTS messaging."{Index}";""", suppressTransaction: true);
        }
    }
}
