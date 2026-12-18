PRAGMA foreign_keys = OFF;
BEGIN TRANSACTION;

DROP VIEW "BigOrders";

DROP TABLE "Old";

CREATE TABLE "__codalus_new_Customers" (
    "Id" INTEGER NOT NULL,
    "Name" TEXT NOT NULL,
    "Email" TEXT,
    CONSTRAINT "PK_Customers" PRIMARY KEY ("Id")
);

INSERT INTO "__codalus_new_Customers" ("Id", "Name") SELECT "Id", "Name" FROM "Customers";

DROP TABLE "Customers";

ALTER TABLE "__codalus_new_Customers" RENAME TO "Customers";

CREATE TABLE "__codalus_new_Orders" (
    "Id" INTEGER NOT NULL,
    "CustomerId" INTEGER NOT NULL,
    "Total" NUMERIC(12,2),
    "Placed" TEXT DEFAULT CURRENT_TIMESTAMP,
    CONSTRAINT "PK_Orders" PRIMARY KEY ("Id"),
    CONSTRAINT "FK_Orders_Customers" FOREIGN KEY ("CustomerId") REFERENCES "Customers" ("Id")
);

INSERT INTO "__codalus_new_Orders" ("Id", "CustomerId", "Total") SELECT "Id", "CustomerId", "Total" FROM "Orders";

DROP TABLE "Orders";

ALTER TABLE "__codalus_new_Orders" RENAME TO "Orders";

CREATE TABLE "Products" (
    "Id" INTEGER NOT NULL,
    "Name" TEXT NOT NULL,
    CONSTRAINT "PK_Products" PRIMARY KEY ("Id")
);

CREATE INDEX "IX_Orders_CustomerId" ON "Orders" ("CustomerId");

CREATE UNIQUE INDEX "IX_Products_Name" ON "Products" ("Name");

CREATE VIEW "BigOrders" AS SELECT Id, Total FROM "Orders" WHERE Total > 100;

COMMIT;
PRAGMA foreign_keys = ON;
