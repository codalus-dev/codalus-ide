BEGIN TRANSACTION;

DROP VIEW "main"."BigOrders";

DROP TABLE "main"."Old";

ALTER TABLE "main"."Customers" DROP COLUMN "Legacy";

ALTER TABLE "main"."Customers" ADD COLUMN "Email" VARCHAR;

CREATE TABLE "main"."__codalus_new_Orders" (
    "Id" INTEGER NOT NULL,
    "CustomerId" INTEGER NOT NULL,
    "Total" DECIMAL(12,2),
    "Placed" TIMESTAMP DEFAULT current_timestamp,
    CONSTRAINT "PK_Orders" PRIMARY KEY ("Id"),
    CONSTRAINT "FK_Orders_Customers" FOREIGN KEY ("CustomerId") REFERENCES "main"."Customers" ("Id")
);

INSERT INTO "main"."__codalus_new_Orders" ("Id", "CustomerId", "Total") SELECT "Id", "CustomerId", "Total" FROM "main"."Orders";

DROP TABLE "main"."Orders";

ALTER TABLE "main"."__codalus_new_Orders" RENAME TO "Orders";

CREATE TABLE "main"."Products" (
    "Id" INTEGER NOT NULL,
    "Name" VARCHAR NOT NULL,
    CONSTRAINT "PK_Products" PRIMARY KEY ("Id")
);

CREATE INDEX "IX_Orders_CustomerId" ON "main"."Orders" ("CustomerId");

CREATE UNIQUE INDEX "IX_Products_Name" ON "main"."Products" ("Name");

CREATE VIEW "main"."BigOrders" AS SELECT Id, Total FROM "main"."Orders" WHERE Total > 100;

COMMIT;
