-- MySQL commits each statement that changes the schema on its own: a failed statement leaves the ones before it done.

DROP VIEW `BigOrders`;

DROP PROCEDURE `Gone`;

DROP INDEX `IX_Orders_Total` ON `Orders`;

DROP TABLE `Old`;

ALTER TABLE `Customers` DROP COLUMN `Legacy`;

ALTER TABLE `Customers` ADD COLUMN `Email` varchar(100) NULL;

ALTER TABLE `Orders` ADD COLUMN `Placed` datetime NULL DEFAULT CURRENT_TIMESTAMP;

ALTER TABLE `Orders` MODIFY COLUMN `Total` decimal(12,2) NULL;

CREATE TABLE `Products` (
    `Id` int NOT NULL,
    `Name` varchar(100) NOT NULL,
    PRIMARY KEY (`Id`)
);

CREATE INDEX `IX_Orders_CustomerId` ON `Orders` (`CustomerId`);

CREATE UNIQUE INDEX `IX_Products_Name` ON `Products` (`Name`);

ALTER TABLE `Orders` ADD CONSTRAINT `FK_Orders_Customers` FOREIGN KEY (`CustomerId`) REFERENCES `Customers` (`Id`);

CREATE VIEW `BigOrders` AS SELECT Id, Total FROM `Orders` WHERE Total > 100;

