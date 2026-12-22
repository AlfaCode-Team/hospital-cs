-- TABLES THE CLOUD DOES NOT HAVE, AND MUST NEVER BE SENT ONE.
--
-- `hms-schema.sql` beside this file is the cloud's schema VERBATIM, which is
-- what makes synchronisation a whole-row upsert with nothing to map. Adding a
-- table to that file would end that property quietly: it would look like a
-- hospital table, and the first person to add it to SyncCatalogue would be
-- pushing a column the cloud has never heard of.
--
-- So anything this node needs for ITSELF lives here and is prefixed `node_`,
-- not `hms_`. The prefix is the whole guarantee: SyncCatalogue lists only
-- `hms_` tables, SyncCatalogue.AssertSynced refuses a table by MEMBERSHIP of
-- that list rather than by a pattern, and so a `node_` table cannot reach a
-- push even by mistake.

-- Rows the cloud REFUSED, kept until somebody says they have dealt with them.
--
-- A push advances its cursor past a rejected row on purpose — see SyncService —
-- because a row the cloud will never accept would otherwise bury every later
-- row behind it for ever. But "advance past it" used to mean "destroy it": the
-- rejection went into one log line and `last_error`, which the same leg then
-- set back to NULL. For hms_payments that is money that was taken and does not
-- exist anywhere.
CREATE TABLE "node_sync_rejects" (
    "id" TEXT NOT NULL,
    "direction" TEXT NOT NULL,          -- 'push' (the cloud refused ours) | 'pull' (we refused the cloud's)
    "table_name" TEXT,
    "row_id" TEXT,
    "rev" INTEGER,
    "reason" TEXT NOT NULL,
    -- The WHOLE row as JSON. Without it a rejection names a row that the next
    -- edit may already have changed, so there is nothing left to re-submit by
    -- hand — which is the only remedy a natural-key collision has.
    "payload" TEXT,
    "occurred_at" TEXT NOT NULL,
    "cleared_at" TEXT,
    "cleared_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE INDEX "node_sync_rejects_open" ON "node_sync_rejects" ("cleared_at", "occurred_at");

-- Small facts about this computer that are nobody else's business: the measured
-- difference between its clock and the cloud's, when that was last checked.
-- Deliberately NOT hms_settings — that table is owner-owned shared data and is
-- pushed up, so a node's own housekeeping would arrive in the cloud as a
-- hospital-wide setting.
CREATE TABLE "node_state" (
    "key" TEXT NOT NULL,
    "value" TEXT,
    "updated_at" TEXT NOT NULL,
    PRIMARY KEY ("key")
);

-- The printers attached to THIS computer, or reachable from it.
--
-- NODE-LOCAL AND NOT `hms_settings`, WHICH IS THE WHOLE POINT. A till's printer
-- is a fact about one machine in one room: the cashier's desk has an 80mm
-- thermal printer on USB, the records office has an A4 laser down the corridor
-- at 10.0.0.31. `hms_settings` is owner-owned shared data and is PUSHED to the
-- cloud, so a printer address stored there would arrive in the cloud as a
-- hospital-wide setting and every other branch would inherit one desk's
-- hardware.
--
-- `role` IS WHAT THE REST OF THE SYSTEM ASKS FOR, not a printer's name. Code
-- says "print this receipt" and the registry answers with whichever printer is
-- the default for `receipt` on this node — so moving a receipt printer, or
-- replacing it with a different make, is a row here and no code change at all.
CREATE TABLE "node_printers" (
    "id" TEXT NOT NULL,
    "name" TEXT NOT NULL,               -- what a human calls it: 'Front desk thermal'
    "role" TEXT NOT NULL,               -- 'receipt' | 'report' | 'label'
    "transport" TEXT NOT NULL,          -- 'tcp' | 'windows' | 'cups' | 'folder'
    "address" TEXT NOT NULL,            -- '10.0.0.31:9100' | a queue name | a directory
    -- 'roll80' | 'roll58' | 'a4' | 'a5'. The WIDTH the document is laid out for,
    -- which is not inferable from the transport: an 80mm thermal printer and an
    -- A4 laser are both reachable over tcp:9100.
    "paper" TEXT NOT NULL DEFAULT 'roll80',
    -- The make: 'xprinter-80' | 'xprinter-58' | 'escpos-80' | 'escpos-58' |
    -- 'escpos-80-plain-cut' | 'page'. It supplies the defaults for the paper,
    -- the cut and the drawer when a printer is first set up, and at print time
    -- it decides ONE thing — which cut command the printer answers to, because
    -- that is the command "ESC/POS compatible" printers disagree about.
    --
    -- DEFAULTED, SO EVERY PRINTER SET UP BEFORE THIS COLUMN EXISTED KEEPS ITS
    -- BEHAVIOUR. 'escpos-80' is an 80mm roll cut with GS V 66 0, which is what
    -- the document builder used to send unconditionally. A node that takes this
    -- build must not start cutting differently on the hardware it already has.
    "model" TEXT NOT NULL DEFAULT 'escpos-80',
    "is_default" INTEGER NOT NULL DEFAULT 0,
    "is_enabled" INTEGER NOT NULL DEFAULT 1,
    "cut_paper" INTEGER NOT NULL DEFAULT 1,
    "open_drawer" INTEGER NOT NULL DEFAULT 0,
    -- The last time this printer took a job, and the last time it refused one.
    -- Both are kept: "it worked at 08:14 and failed at 08:19" is a different
    -- problem from "it has never worked", and the second is almost always a
    -- wrong address rather than a broken printer.
    "last_ok_at" TEXT,
    "last_error" TEXT,
    "last_error_at" TEXT,
    "created_at" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL,
    PRIMARY KEY ("id")
);

CREATE UNIQUE INDEX "node_printers_name" ON "node_printers" ("name");
CREATE INDEX "node_printers_role" ON "node_printers" ("role", "is_default");

-- Jobs that have been rendered but have not reached paper yet.
--
-- PRN-5: "If the printer is offline, the app shows an error and allows retry or
-- save as PDF. It never loses the sale." That promise needs somewhere to put the
-- bytes. A receipt whose printer was switched off is not an error to show and
-- forget — the patient is standing there, the payment is committed, and the
-- paper has to come out of that printer when it comes back.
--
-- THE BYTES ARE STORED, NOT THE INPUTS. Re-rendering later would re-read a bill
-- that may have been edited in between, so the retry would print a different
-- receipt from the one the cashier read out. What was rendered is what prints.
CREATE TABLE "node_print_queue" (
    "id" TEXT NOT NULL,
    -- The `hms_print_log` row this job is the paper for. Voiding that row when
    -- this job is abandoned is what releases the copy number — see PrintService.
    "print_log_id" TEXT,
    "printer_id" TEXT,
    "document" TEXT NOT NULL,
    "document_id" TEXT NOT NULL,
    "copy" INTEGER NOT NULL DEFAULT 1,
    "kind" TEXT NOT NULL,               -- 'escpos' | 'pdf' | 'text'
    "payload" BLOB NOT NULL,
    "state" TEXT NOT NULL,              -- 'pending' | 'delivered' | 'abandoned'
    "attempts" INTEGER NOT NULL DEFAULT 0,
    "last_error" TEXT,
    "queued_at" TEXT NOT NULL,
    "queued_by" TEXT,
    "delivered_at" TEXT,
    PRIMARY KEY ("id")
);

CREATE INDEX "node_print_queue_open" ON "node_print_queue" ("state", "queued_at");
