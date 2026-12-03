using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Messaging.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Tarjeta as2US1vM (spec 2026-12-03 § 5 y § 6): migración de datos, sin cambio de esquema. Marca en <c>details</c> los textos automáticos
    /// de Soporte que ya se guardaron sin marca, para que el reporte los deje de contar como respuesta humana con la misma regla que a los
    /// nuevos (<c>OutboundAutomaticJson</c>). Criterio estrecho, todo a la vez: saliente de texto con autor miembro, en vivo, sin
    /// <c>details</c>, con <c>client_id</c> versión 8 (sólo los derivan <c>SupportOpeningSender.ClientIdFor</c> y
    /// <c>SupportSurveyPrompt.ClientIdFor</c>; <c>System.Guid</c> guarda los bytes 6-7 al revés, así que la versión es el primer dígito del
    /// tercer grupo) y el texto de la encuesta o el prefijo de la apertura. Los textos se copiaron de las constantes de Soporte el
    /// 2026-12-03 y quedan literales: la migración no cambia aunque el texto cambie después.
    /// <para>Sólo escribe donde <c>details</c> es nulo: no pisa ni borra nada, y correrla otra vez no toca ninguna fila. <c>Down</c> no hace
    /// nada: la marca no estorba al código viejo.</para>
    /// </summary>
    public partial class MarkAutomaticSupportTexts : Migration
    {
        internal const string BackfillSql =
            """
            UPDATE messaging.messages
            SET details = CASE
                    WHEN text = 'Gracias. Si quieres, cuéntanos en un mensaje por qué elegiste esa opción.'
                        THEN '{"automatic": "SupportSurveyPrompt"}'::jsonb
                    ELSE '{"automatic": "SupportOpening"}'::jsonb
                END
            WHERE direction = 2
              AND kind = 1
              AND sent_by_kind = 1
              AND NOT imported
              AND details IS NULL
              AND client_id IS NOT NULL
              AND substring(client_id::text, 15, 1) = '8'
              AND (text = 'Gracias. Si quieres, cuéntanos en un mensaje por qué elegiste esa opción.'
                   OR text LIKE 'Registramos tu caso %');
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(BackfillSql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Ver el summary: la marca se queda.
        }
    }
}
