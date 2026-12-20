using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControlCenter.Api.Dados.Migrations
{
    /// <inheritdoc />
    public partial class Idempotencia : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Idempotencias",
                columns: table => new
                {
                    Chave = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    Usuario = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Metodo = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    Caminho = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    CorpoJson = table.Column<string>(type: "TEXT", maxLength: 16000, nullable: false),
                    CriadoUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Idempotencias", x => new { x.Chave, x.Usuario, x.Metodo, x.Caminho });
                });

            migrationBuilder.CreateIndex(
                name: "IX_Idempotencias_CriadoUtc",
                table: "Idempotencias",
                column: "CriadoUtc");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Idempotencias");
        }
    }
}
