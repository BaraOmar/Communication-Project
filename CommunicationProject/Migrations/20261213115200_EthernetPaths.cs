using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CommunicationProject.Migrations
{
    /// <inheritdoc />
    public partial class EthernetPaths : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "EthernetNumber",
                table: "MuxPorts",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "Version",
                table: "MuxPorts",
                type: "rowversion",
                rowVersion: true,
                nullable: false,
                defaultValue: new byte[0]);

            migrationBuilder.AddColumn<string>(
                name: "EthernetPrefix",
                table: "MuxCards",
                type: "nvarchar(8)",
                maxLength: 8,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "EthernetLaneId",
                table: "E1s",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "EthernetPortId",
                table: "E1s",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "Version",
                table: "E1s",
                type: "rowversion",
                rowVersion: true,
                nullable: false,
                defaultValue: new byte[0]);

            migrationBuilder.CreateTable(
                name: "EthernetLanes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    GroupId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Ordinal = table.Column<int>(type: "int", nullable: false),
                    SourceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Source = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    DestinationId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Destination = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    HeadId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Released = table.Column<bool>(type: "bit", nullable: false),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    Trace = table.Column<string>(type: "nvarchar(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EthernetLanes", x => x.Id);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_EthernetNumber",
                table: "MuxPorts",
                sql: "EthernetNumber IS NULL OR (EthernetNumber > 0 AND EthernetNumber % 2 = 0)");

            migrationBuilder.CreateIndex(
                name: "IX_E1s_EthernetLaneId",
                table: "E1s",
                column: "EthernetLaneId");

            migrationBuilder.CreateIndex(
                name: "IX_E1s_EthernetPortId",
                table: "E1s",
                column: "EthernetPortId");

            migrationBuilder.CreateIndex(
                name: "IX_EthernetLanes_GroupId_Ordinal",
                table: "EthernetLanes",
                columns: new[] { "GroupId", "Ordinal" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_E1s_EthernetLanes_EthernetLaneId",
                table: "E1s",
                column: "EthernetLaneId",
                principalTable: "EthernetLanes",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_E1s_MuxPorts_EthernetPortId",
                table: "E1s",
                column: "EthernetPortId",
                principalTable: "MuxPorts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_E1s_EthernetLanes_EthernetLaneId",
                table: "E1s");

            migrationBuilder.DropForeignKey(
                name: "FK_E1s_MuxPorts_EthernetPortId",
                table: "E1s");

            migrationBuilder.DropTable(
                name: "EthernetLanes");

            migrationBuilder.DropCheckConstraint(
                name: "CK_EthernetNumber",
                table: "MuxPorts");

            migrationBuilder.DropIndex(
                name: "IX_E1s_EthernetLaneId",
                table: "E1s");

            migrationBuilder.DropIndex(
                name: "IX_E1s_EthernetPortId",
                table: "E1s");

            migrationBuilder.DropColumn(
                name: "EthernetNumber",
                table: "MuxPorts");

            migrationBuilder.DropColumn(
                name: "Version",
                table: "MuxPorts");

            migrationBuilder.DropColumn(
                name: "EthernetPrefix",
                table: "MuxCards");

            migrationBuilder.DropColumn(
                name: "EthernetLaneId",
                table: "E1s");

            migrationBuilder.DropColumn(
                name: "EthernetPortId",
                table: "E1s");

            migrationBuilder.DropColumn(
                name: "Version",
                table: "E1s");
        }
    }
}
