using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CommunicationProject.Migrations
{
    /// <inheritdoc />
    public partial class ddathndpoints : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PathEndpoints",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CustomerConnectionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Role = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    E1Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MuxPortId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PathEndpoints", x => x.Id);
                    table.CheckConstraint("CK_PathEndpoints_Role", "[Role] IN ('Source', 'Destination')");
                    table.ForeignKey(
                        name: "FK_PathEndpoints_CustomerConnections_CustomerConnectionId",
                        column: x => x.CustomerConnectionId,
                        principalTable: "CustomerConnections",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PathEndpoints_E1s_E1Id",
                        column: x => x.E1Id,
                        principalTable: "E1s",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PathEndpoints_MuxPorts_MuxPortId",
                        column: x => x.MuxPortId,
                        principalTable: "MuxPorts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PathEndpoints_CustomerConnectionId_Role",
                table: "PathEndpoints",
                columns: new[] { "CustomerConnectionId", "Role" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PathEndpoints_E1Id",
                table: "PathEndpoints",
                column: "E1Id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PathEndpoints_MuxPortId",
                table: "PathEndpoints",
                column: "MuxPortId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PathEndpoints");
        }
    }
}
