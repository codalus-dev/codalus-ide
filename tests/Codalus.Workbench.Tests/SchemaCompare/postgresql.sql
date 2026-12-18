BEGIN TRANSACTION;

DROP VIEW "public"."BigOrders";

DROP PROCEDURE "public"."Gone";

DROP INDEX "public"."IX_Orders_Total";

DROP TABLE "public"."Old";

ALTER TABLE "public"."Customers" DROP COLUMN "Legacy";

ALTER TABLE "public"."Customers" ADD COLUMN "Email" character varying(100);

ALTER TABLE "public"."Orders" ADD COLUMN "Placed" timestamp without time zone DEFAULT now();

ALTER TABLE "public"."Orders" ALTER COLUMN "Total" TYPE numeric(12,2) USING "Total"::numeric(12,2);

CREATE TABLE "public"."Products" (
    "Id" integer NOT NULL,
    "Name" character varying(100) NOT NULL,
    CONSTRAINT "PK_Products" PRIMARY KEY ("Id")
);

CREATE INDEX "IX_Orders_CustomerId" ON "public"."Orders" ("CustomerId");

CREATE UNIQUE INDEX "IX_Products_Name" ON "public"."Products" ("Name");

ALTER TABLE "public"."Orders" ADD CONSTRAINT "FK_Orders_Customers" FOREIGN KEY ("CustomerId") REFERENCES "public"."Customers" ("Id");

CREATE VIEW "public"."BigOrders" AS SELECT Id, Total FROM "public"."Orders" WHERE Total > 100;

COMMIT;
