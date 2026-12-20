-- The hospital tenant schema, lifted verbatim from a provisioned PHP tenant
-- database so a local row has exactly the columns the cloud expects.
-- Generated from PROJECTS/hospital/database/tenants/hkmnode.sqlite
--
-- The seven December 2026 department modules (clinical coding, radiology,
-- maternity, theatre, blood bank, mobile money, DHIS2) were added on
-- 2026-12-15 so this node can serve their screens offline. Their tables are
-- lifted from the same tenant the node syncs with, which carries every
-- migration except `2026_12_15_000001_add_line_no_to_line_items` -- so the
-- six `*_items` tables below keep the `line_no` THIS file already had and
-- the tenant dump does not. Never regenerate this file wholesale from a
-- tenant database: it would drop that column and the index on it.

CREATE TABLE "hms_access_grants" (
    "id" TEXT NOT NULL,
    "user_id" TEXT NOT NULL,
    "module" TEXT NOT NULL,
    "level" TEXT NOT NULL,
    "granted_by" TEXT,
    "granted_at" TEXT NOT NULL,
    "expires_at" TEXT NOT NULL,
    "reason" TEXT NOT NULL,
    "revoked_at" TEXT,
    "revoked_by" TEXT,
    "revoke_reason" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_accounts" (
    "id" TEXT NOT NULL,
    "code" TEXT NOT NULL,
    "name" TEXT NOT NULL,
    "account_type" TEXT NOT NULL,
    "parent_id" TEXT,
    "is_bank" INTEGER NOT NULL DEFAULT 0,
    "is_active" INTEGER NOT NULL DEFAULT 1,
    "opening_balance" INTEGER NOT NULL DEFAULT 0,
    "notes" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_admissions" (
    "id" TEXT NOT NULL,
    "admission_no" TEXT NOT NULL,
    "visit_id" TEXT NOT NULL,
    "patient_id" TEXT NOT NULL,
    "ward_id" TEXT,
    "bed_id" TEXT,
    "admitting_doctor_id" TEXT,
    "attending_doctor_id" TEXT,
    "admitted_at" TEXT NOT NULL,
    "admitted_by" TEXT,
    "admission_reason" TEXT,
    "expected_days" INTEGER,
    "expected_discharge_on" TEXT,
    "status" TEXT NOT NULL DEFAULT 'admitted',
    "discharged_at" TEXT,
    "discharged_by" TEXT,
    "discharge_type" TEXT,
    "discharge_notes" TEXT,
    "charged_at" TEXT,
    "charged_amount" INTEGER NOT NULL DEFAULT 0,
    "charged_days" INTEGER NOT NULL DEFAULT 0,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_anc_visits" (
    "id" TEXT NOT NULL,
    "pregnancy_id" TEXT NOT NULL,
    "visit_id" TEXT NOT NULL,
    "patient_id" TEXT NOT NULL,
    "contact_no" INTEGER NOT NULL,
    "contact_date" TEXT NOT NULL,
    "gestation_weeks" INTEGER NOT NULL,
    "fundal_height_cm" INTEGER,
    "presentation" TEXT,
    "fetal_heart_rate" INTEGER,
    "iptp_dose" INTEGER,
    "tt_dose" INTEGER,
    "iron_folate_given" INTEGER NOT NULL DEFAULT 0,
    "itn_given" INTEGER NOT NULL DEFAULT 0,
    "hiv_test_done" INTEGER NOT NULL DEFAULT 0,
    "hiv_result_known" INTEGER NOT NULL DEFAULT 0,
    "syphilis_test_done" INTEGER NOT NULL DEFAULT 0,
    "next_appointment_on" TEXT,
    "notes" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_appointments" (
    "id" TEXT NOT NULL,
    "appointment_no" TEXT NOT NULL,
    "patient_id" TEXT NOT NULL,
    "staff_id" TEXT,
    "speciality" TEXT,
    "starts_at" TEXT NOT NULL,
    "ends_at" TEXT NOT NULL,
    "status" TEXT NOT NULL DEFAULT 'booked',
    "category" TEXT,
    "notes" TEXT,
    "visit_id" TEXT,
    "arrived_at" TEXT,
    "followup_id" TEXT,
    "reminder_sent_at" TEXT,
    "cancelled_at" TEXT,
    "cancelled_by" TEXT,
    "cancel_reason" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_approval_requests" (
    "id" TEXT NOT NULL,
    "request_no" TEXT NOT NULL,
    "action" TEXT NOT NULL,
    "entity" TEXT,
    "entity_id" TEXT,
    "summary" TEXT NOT NULL,
    "reason" TEXT NOT NULL,
    "details" TEXT,
    "requested_by" TEXT,
    "requested_by_name" TEXT,
    "requested_at" TEXT NOT NULL,
    "status" TEXT NOT NULL DEFAULT 'pending',
    "decided_by" TEXT,
    "decided_by_name" TEXT,
    "decided_at" TEXT,
    "decision_notes" TEXT,
    "expires_at" TEXT,
    "consumed_at" TEXT,
    "consumed_by" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_asset_services" (
    "id" TEXT NOT NULL,
    "asset_id" TEXT NOT NULL,
    "service_type" TEXT NOT NULL DEFAULT 'routine',
    "performed_on" TEXT NOT NULL,
    "performed_by" TEXT,
    "provider" TEXT,
    "cost" INTEGER NOT NULL DEFAULT 0,
    "notes" TEXT,
    "next_due_on" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_assets" (
    "id" TEXT NOT NULL,
    "asset_no" TEXT NOT NULL,
    "name" TEXT NOT NULL,
    "category" TEXT,
    "serial_no" TEXT,
    "location" TEXT,
    "vendor_id" TEXT,
    "purchased_on" TEXT,
    "purchase_cost" INTEGER NOT NULL DEFAULT 0,
    "warranty_until" TEXT,
    "status" TEXT NOT NULL DEFAULT 'in_service',
    "assigned_to" TEXT,
    "service_interval_days" INTEGER NOT NULL DEFAULT 0,
    "next_service_on" TEXT,
    "notes" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_audit_log" (
    "id" TEXT NOT NULL,
    "branch_id" TEXT,
    "user_id" TEXT,
    "username" TEXT,
    "action" TEXT NOT NULL,
    "entity" TEXT,
    "entity_id" TEXT,
    "details" TEXT,
    "ip" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "created_at" TEXT NOT NULL,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_bank_transactions" (
    "id" TEXT NOT NULL,
    "account_id" TEXT NOT NULL,
    "txn_type" TEXT NOT NULL,
    "txn_date" TEXT NOT NULL,
    "reference" TEXT,
    "payee" TEXT,
    "amount" INTEGER NOT NULL,
    "counter_account_id" TEXT,
    "counter_transaction_id" TEXT,
    "vendor_bill_id" TEXT,
    "shift_id" TEXT,
    "memo" TEXT,
    "reconciled_at" TEXT,
    "reconciled_by" TEXT,
    "statement_ref" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_bed_assignments" (
    "id" TEXT NOT NULL,
    "admission_id" TEXT NOT NULL,
    "bed_id" TEXT NOT NULL,
    "ward_id" TEXT NOT NULL,
    "bed_label" TEXT NOT NULL,
    "daily_rate" INTEGER NOT NULL DEFAULT 0,
    "from_at" TEXT NOT NULL,
    "to_at" TEXT,
    "reason" TEXT,
    "moved_by" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_beds" (
    "id" TEXT NOT NULL,
    "ward_id" TEXT NOT NULL,
    "bed_no" TEXT NOT NULL,
    "status" TEXT NOT NULL DEFAULT 'available',
    "daily_rate" INTEGER,
    "is_active" INTEGER NOT NULL DEFAULT 1,
    "notes" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_bill_items" (
    "id" TEXT NOT NULL,
    "bill_id" TEXT NOT NULL,
    "item_type" TEXT NOT NULL,
    "item_id" TEXT,
    "source_id" TEXT,
    "description" TEXT NOT NULL,
    "quantity" INTEGER NOT NULL DEFAULT 1,
    "unit_price" INTEGER NOT NULL DEFAULT 0,
    "line_total" INTEGER NOT NULL DEFAULT 0,
    "unit_cost" INTEGER NOT NULL DEFAULT 0,
    "line_no" INTEGER NOT NULL DEFAULT 0,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_bills" (
    "id" TEXT NOT NULL,
    "bill_no" TEXT NOT NULL,
    "visit_id" TEXT,
    "patient_id" TEXT,
    "patient_name" TEXT,
    "total" INTEGER NOT NULL DEFAULT 0,
    "paid" INTEGER NOT NULL DEFAULT 0,
    "balance" INTEGER NOT NULL DEFAULT 0,
    "status" TEXT NOT NULL DEFAULT 'open',
    "is_counter_sale" INTEGER NOT NULL DEFAULT 0,
    "shift_id" TEXT,
    "closed_at" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT, "payer_id" TEXT, "scheme_id" TEXT, "member_id" TEXT, "payer_amount" INTEGER NOT NULL DEFAULT 0, "copay_amount" INTEGER NOT NULL DEFAULT 0, "released_at" TEXT, "released_by" TEXT, "release_reason" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_births" (
    "id" TEXT NOT NULL,
    "delivery_id" TEXT NOT NULL,
    "patient_id" TEXT NOT NULL,
    "birth_order" INTEGER NOT NULL,
    "birth_at" TEXT NOT NULL,
    "sex" TEXT NOT NULL,
    "outcome" TEXT NOT NULL,
    "birth_weight_g" INTEGER,
    "apgar_1" INTEGER,
    "apgar_5" INTEGER,
    "resuscitation_required" INTEGER NOT NULL DEFAULT 0,
    "congenital_abnormality" TEXT,
    "breastfed_within_1h" INTEGER,
    "bcg_given" INTEGER NOT NULL DEFAULT 0,
    "polio0_given" INTEGER NOT NULL DEFAULT 0,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_blood_component_prices" (
    "id" TEXT NOT NULL,
    "component" TEXT NOT NULL,
    "service_id" TEXT NOT NULL,
    "is_active" INTEGER NOT NULL DEFAULT 1,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_blood_donations" (
    "id" TEXT NOT NULL,
    "donor_id" TEXT NOT NULL,
    "collected_at" TEXT NOT NULL,
    "collected_by" TEXT,
    "volume_ml" INTEGER NOT NULL,
    "blood_group" TEXT NOT NULL,
    "rhesus" TEXT NOT NULL,
    "screen_hiv" TEXT NOT NULL DEFAULT 'not_tested',
    "screen_hepatitis_b" TEXT NOT NULL DEFAULT 'not_tested',
    "screen_hepatitis_c" TEXT NOT NULL DEFAULT 'not_tested',
    "screen_syphilis" TEXT NOT NULL DEFAULT 'not_tested',
    "screened_at" TEXT,
    "screened_by" TEXT,
    "release_decision" TEXT NOT NULL DEFAULT 'pending',
    "decision_reason" TEXT,
    "notes" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_blood_donors" (
    "id" TEXT NOT NULL,
    "donor_no" TEXT NOT NULL,
    "full_name" TEXT NOT NULL,
    "date_of_birth" TEXT NOT NULL,
    "sex" TEXT NOT NULL,
    "blood_group" TEXT,
    "rhesus" TEXT,
    "phone" TEXT,
    "address" TEXT,
    "donor_type" TEXT NOT NULL DEFAULT 'voluntary',
    "last_donated_on" TEXT,
    "is_deferred" INTEGER NOT NULL DEFAULT 0,
    "deferred_until" TEXT,
    "deferral_reason" TEXT,
    "is_active" INTEGER NOT NULL DEFAULT 1,
    "status_reason" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_blood_requests" (
    "id" TEXT NOT NULL,
    "patient_id" TEXT NOT NULL,
    "visit_id" TEXT NOT NULL,
    "requested_by" TEXT,
    "component" TEXT NOT NULL,
    "units_requested" INTEGER NOT NULL,
    "units_issued" INTEGER NOT NULL DEFAULT 0,
    "indication" TEXT NOT NULL,
    "urgency" TEXT NOT NULL DEFAULT 'routine',
    "required_by" TEXT,
    "status" TEXT NOT NULL DEFAULT 'requested',
    "cancelled_at" TEXT,
    "cancelled_by" TEXT,
    "cancel_reason" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_blood_units" (
    "id" TEXT NOT NULL,
    "donation_id" TEXT NOT NULL,
    "unit_no" TEXT NOT NULL,
    "component" TEXT NOT NULL,
    "blood_group" TEXT NOT NULL,
    "rhesus" TEXT NOT NULL,
    "volume_ml" INTEGER NOT NULL,
    "collected_on" TEXT NOT NULL,
    "expires_on" TEXT NOT NULL,
    "storage_location" TEXT,
    "status" TEXT NOT NULL DEFAULT 'quarantine',
    "discard_reason" TEXT,
    "reserved_for_request_id" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_branches" (
    "id" TEXT NOT NULL,
    "code" TEXT NOT NULL,
    "name" TEXT NOT NULL,
    "address" TEXT,
    "phone" TEXT,
    "is_active" INTEGER NOT NULL DEFAULT 1,
    "sync_key_hash" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_claims" (
    "id" TEXT NOT NULL,
    "claim_no" TEXT NOT NULL,
    "payer_id" TEXT NOT NULL,
    "scheme_id" TEXT,
    "member_id" TEXT,
    "patient_id" TEXT NOT NULL,
    "visit_id" TEXT,
    "bill_id" TEXT NOT NULL,
    "payment_id" TEXT,
    "preauth_id" TEXT,
    "claimed_amount" INTEGER NOT NULL DEFAULT 0,
    "approved_amount" INTEGER NOT NULL DEFAULT 0,
    "copay_amount" INTEGER NOT NULL DEFAULT 0,
    "paid_amount" INTEGER NOT NULL DEFAULT 0,
    "status" TEXT NOT NULL DEFAULT 'draft',
    "reference" TEXT,
    "submitted_at" TEXT,
    "submitted_by" TEXT,
    "decided_at" TEXT,
    "decided_by" TEXT,
    "decision_notes" TEXT,
    "payer_invoice_id" TEXT,
    "paid_at" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_consultations" (
    "id" TEXT NOT NULL,
    "visit_id" TEXT NOT NULL,
    "doctor_id" TEXT,
    "complaints" TEXT,
    "examination" TEXT,
    "diagnosis" TEXT,
    "notes" TEXT,
    "started_at" TEXT NOT NULL,
    "closed_at" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_crossmatches" (
    "id" TEXT NOT NULL,
    "request_id" TEXT NOT NULL,
    "unit_id" TEXT NOT NULL,
    "patient_blood_group" TEXT NOT NULL,
    "patient_rhesus" TEXT NOT NULL,
    "method" TEXT NOT NULL,
    "result" TEXT NOT NULL,
    "valid_until" TEXT NOT NULL,
    "crossmatched_by" TEXT,
    "crossmatched_at" TEXT NOT NULL,
    "notes" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_deliveries" (
    "id" TEXT NOT NULL,
    "pregnancy_id" TEXT NOT NULL,
    "admission_id" TEXT NOT NULL,
    "visit_id" TEXT NOT NULL,
    "patient_id" TEXT NOT NULL,
    "labour_onset_at" TEXT,
    "delivered_at" TEXT NOT NULL,
    "mode" TEXT NOT NULL,
    "place" TEXT NOT NULL,
    "conducted_by_id" TEXT,
    "conducted_by_name" TEXT,
    "first_stage_minutes" INTEGER,
    "second_stage_minutes" INTEGER,
    "third_stage_minutes" INTEGER,
    "blood_loss_ml" INTEGER,
    "placenta_complete" INTEGER,
    "perineal_tear" TEXT,
    "complications" TEXT,
    "maternal_outcome" TEXT NOT NULL DEFAULT 'alive',
    "maternal_death_reason" TEXT,
    "referral_id" TEXT,
    "charged_amount" INTEGER NOT NULL DEFAULT 0,
    "charged_sources" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_dhis2_connections" (
    "id" TEXT NOT NULL,
    "base_url" TEXT NOT NULL,
    "auth_mode" TEXT NOT NULL,
    "username" TEXT,
    "secret_enc" TEXT NOT NULL,
    "secret_hint" TEXT NOT NULL,
    "is_active" INTEGER NOT NULL DEFAULT 1,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_dhis2_datasets" (
    "id" TEXT NOT NULL,
    "code" TEXT NOT NULL,
    "name" TEXT NOT NULL,
    "period_type" TEXT NOT NULL,
    "dhis2_dataset_uid" TEXT NOT NULL,
    "org_unit_uid" TEXT NOT NULL,
    "is_active" INTEGER NOT NULL DEFAULT 1,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_dhis2_elements" (
    "id" TEXT NOT NULL,
    "dataset_id" TEXT NOT NULL,
    "dhis2_element_uid" TEXT NOT NULL,
    "category_option_combo_uid" TEXT,
    "label" TEXT NOT NULL,
    "source_key" TEXT NOT NULL,
    "source_filters" TEXT,
    "is_active" INTEGER NOT NULL DEFAULT 1,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_dhis2_report_values" (
    "id" TEXT NOT NULL,
    "report_id" TEXT NOT NULL,
    "element_id" TEXT NOT NULL,
    "element_label" TEXT NOT NULL,
    "dhis2_element_uid" TEXT NOT NULL,
    "category_option_combo_uid" TEXT,
    "source_key" TEXT NOT NULL,
    "computed_value" INTEGER,
    "unavailable_reason" TEXT,
    "override_value" INTEGER,
    "override_reason" TEXT,
    "overridden_at" TEXT,
    "overridden_by" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_dhis2_reports" (
    "id" TEXT NOT NULL,
    "dataset_id" TEXT NOT NULL,
    "dataset_code" TEXT NOT NULL,
    "dataset_name" TEXT NOT NULL,
    "dhis2_dataset_uid" TEXT NOT NULL,
    "org_unit_uid" TEXT NOT NULL,
    "period" TEXT NOT NULL,
    "period_from" TEXT NOT NULL,
    "period_to" TEXT NOT NULL,
    "status" TEXT NOT NULL DEFAULT 'draft',
    "generated_at" TEXT NOT NULL,
    "generated_by" TEXT,
    "submitted_at" TEXT,
    "submitted_by" TEXT,
    "responded_at" TEXT,
    "responded_by" TEXT,
    "response_text" TEXT,
    "rejection_reason" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_diagnoses" (
    "id" TEXT NOT NULL,
    "visit_id" TEXT NOT NULL,
    "patient_id" TEXT NOT NULL,
    "icd10_code" TEXT NOT NULL,
    "icd10_title" TEXT NOT NULL,
    "icd10_chapter" TEXT NOT NULL,
    "diagnosis_type" TEXT NOT NULL,
    "certainty" TEXT NOT NULL,
    "onset_on" TEXT,
    "notes" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_expenses" (
    "id" TEXT NOT NULL,
    "spent_on" TEXT NOT NULL,
    "category" TEXT NOT NULL,
    "description" TEXT NOT NULL,
    "amount" INTEGER NOT NULL,
    "paid_from_shift_id" TEXT,
    "recorded_by" TEXT,
    "recorded_at" TEXT NOT NULL,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT, "account_id" TEXT, "vendor_id" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_followups" (
    "id" TEXT NOT NULL,
    "patient_id" TEXT NOT NULL,
    "visit_id" TEXT,
    "due_on" TEXT NOT NULL,
    "reason" TEXT NOT NULL,
    "status" TEXT NOT NULL DEFAULT 'pending',
    "assigned_to" TEXT,
    "appointment_id" TEXT,
    "contacted_at" TEXT,
    "contacted_by" TEXT,
    "outcome" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_icd10_codes" (
    "id" TEXT NOT NULL,
    "code" TEXT NOT NULL,
    "title" TEXT NOT NULL,
    "chapter" TEXT NOT NULL,
    "block" TEXT,
    "is_billable" INTEGER NOT NULL DEFAULT 0,
    "is_active" INTEGER NOT NULL DEFAULT 1,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_imaging_modalities" (
    "id" TEXT NOT NULL,
    "service_id" TEXT NOT NULL,
    "code" TEXT NOT NULL,
    "modality_type" TEXT NOT NULL,
    "body_region" TEXT,
    "preparation" TEXT,
    "is_active" INTEGER NOT NULL DEFAULT 1,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_imaging_orders" (
    "id" TEXT NOT NULL,
    "visit_id" TEXT NOT NULL,
    "patient_id" TEXT NOT NULL,
    "modality_id" TEXT NOT NULL,
    "study_name" TEXT NOT NULL,
    "modality_type" TEXT NOT NULL,
    "clinical_indication" TEXT NOT NULL,
    "urgency" TEXT NOT NULL DEFAULT 'routine',
    "status" TEXT NOT NULL DEFAULT 'requested',
    "requested_by" TEXT,
    "requested_at" TEXT NOT NULL,
    "scheduled_at" TEXT,
    "performed_by" TEXT,
    "performed_at" TEXT,
    "notes" TEXT,
    "cancelled_by" TEXT,
    "cancelled_at" TEXT,
    "cancel_reason" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_imaging_reports" (
    "id" TEXT NOT NULL,
    "order_id" TEXT NOT NULL,
    "version" INTEGER NOT NULL DEFAULT 1,
    "findings" TEXT NOT NULL,
    "impression" TEXT NOT NULL,
    "recommendation" TEXT,
    "amendment_reason" TEXT,
    "reported_by" TEXT,
    "reported_at" TEXT NOT NULL,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_journal_entries" (
    "id" TEXT NOT NULL,
    "entry_no" TEXT NOT NULL,
    "entry_date" TEXT NOT NULL,
    "memo" TEXT,
    "source_type" TEXT,
    "source_id" TEXT,
    "total_debit" INTEGER NOT NULL DEFAULT 0,
    "total_credit" INTEGER NOT NULL DEFAULT 0,
    "posted_at" TEXT,
    "posted_by" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_journal_lines" (
    "id" TEXT NOT NULL,
    "journal_entry_id" TEXT NOT NULL,
    "account_id" TEXT NOT NULL,
    "account_code" TEXT NOT NULL,
    "debit" INTEGER NOT NULL DEFAULT 0,
    "credit" INTEGER NOT NULL DEFAULT 0,
    "memo" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_lab_orders" (
    "id" TEXT NOT NULL,
    "order_no" TEXT,
    "visit_id" TEXT NOT NULL,
    "patient_id" TEXT NOT NULL,
    "lab_test_id" TEXT NOT NULL,
    "test_name" TEXT NOT NULL,
    "ordered_by" TEXT,
    "status" TEXT NOT NULL DEFAULT 'ordered',
    "ordered_at" TEXT NOT NULL,
    "collected_at" TEXT,
    "collected_by" TEXT,
    "completed_at" TEXT,
    "completed_by" TEXT,
    "released_at" TEXT,
    "notes" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_lab_results" (
    "id" TEXT NOT NULL,
    "lab_order_id" TEXT NOT NULL,
    "field_id" TEXT NOT NULL,
    "field_name" TEXT NOT NULL,
    "unit" TEXT,
    "value" TEXT,
    "normal_min" REAL,
    "normal_max" REAL,
    "is_abnormal" INTEGER NOT NULL DEFAULT 0,
    "entered_at" TEXT NOT NULL,
    "entered_by" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_lab_test_fields" (
    "id" TEXT NOT NULL,
    "lab_test_id" TEXT NOT NULL,
    "field_name" TEXT NOT NULL,
    "unit" TEXT,
    "normal_min" REAL,
    "normal_max" REAL,
    "result_type" TEXT NOT NULL DEFAULT 'numeric',
    "sort_order" INTEGER NOT NULL DEFAULT 0,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_lab_tests" (
    "id" TEXT NOT NULL,
    "name" TEXT NOT NULL,
    "price" INTEGER NOT NULL DEFAULT 0,
    "sample_type" TEXT,
    "notes" TEXT,
    "is_active" INTEGER NOT NULL DEFAULT 1,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_leave_requests" (
    "id" TEXT NOT NULL,
    "user_id" TEXT NOT NULL,
    "leave_type" TEXT NOT NULL DEFAULT 'annual',
    "from_date" TEXT NOT NULL,
    "to_date" TEXT NOT NULL,
    "days" INTEGER NOT NULL DEFAULT 1,
    "reason" TEXT,
    "status" TEXT NOT NULL DEFAULT 'pending',
    "decided_at" TEXT,
    "decided_by" TEXT,
    "decision_notes" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_medication_administrations" (
    "id" TEXT NOT NULL,
    "admission_id" TEXT NOT NULL,
    "prescription_item_id" TEXT,
    "medicine_id" TEXT,
    "medicine_name" TEXT NOT NULL,
    "dose" TEXT,
    "due_at" TEXT NOT NULL,
    "status" TEXT NOT NULL DEFAULT 'due',
    "administered_at" TEXT,
    "administered_by" TEXT,
    "quantity" INTEGER NOT NULL DEFAULT 1,
    "route" TEXT,
    "notes" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_medicines" (
    "id" TEXT NOT NULL,
    "name" TEXT NOT NULL,
    "form" TEXT,
    "strength" TEXT,
    "category" TEXT,
    "unit" TEXT NOT NULL,
    "buy_price" INTEGER NOT NULL DEFAULT 0,
    "sell_price" INTEGER NOT NULL DEFAULT 0,
    "reorder_level" INTEGER NOT NULL DEFAULT 0,
    "is_active" INTEGER NOT NULL DEFAULT 1,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT, "default_vendor_id" TEXT, "track_batches" INTEGER NOT NULL DEFAULT 0, "composition" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_message_reads" (
    "id" TEXT NOT NULL,
    "message_id" TEXT NOT NULL,
    "user_id" TEXT NOT NULL,
    "read_at" TEXT NOT NULL,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_messages" (
    "id" TEXT NOT NULL,
    "from_user_id" TEXT,
    "from_name" TEXT,
    "to_user_id" TEXT,
    "to_role" TEXT,
    "subject" TEXT,
    "body" TEXT NOT NULL,
    "sent_at" TEXT NOT NULL,
    "is_broadcast" INTEGER NOT NULL DEFAULT 0,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_momo_providers" (
    "id" TEXT NOT NULL,
    "provider" TEXT NOT NULL,
    "display_name" TEXT NOT NULL,
    "environment" TEXT NOT NULL,
    "shortcode" TEXT,
    "api_base_url" TEXT NOT NULL,
    "client_id" TEXT,
    "client_secret_enc" TEXT NOT NULL,
    "subscription_key_enc" TEXT,
    "secret_hint" TEXT NOT NULL,
    "callback_base_url" TEXT NOT NULL,
    "callback_token_hash" TEXT NOT NULL,
    "callback_token_hint" TEXT NOT NULL,
    "is_active" INTEGER NOT NULL DEFAULT 1,
    "last_verified_at" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_momo_transactions" (
    "id" TEXT NOT NULL,
    "our_reference" TEXT NOT NULL,
    "client_key" TEXT NOT NULL,
    "provider_id" TEXT NOT NULL,
    "provider" TEXT NOT NULL,
    "direction" TEXT NOT NULL DEFAULT 'collection',
    "external_reference" TEXT,
    "payer_phone" TEXT NOT NULL,
    "amount" INTEGER NOT NULL,
    "currency" TEXT NOT NULL DEFAULT 'UGX',
    "bill_id" TEXT NOT NULL,
    "visit_id" TEXT,
    "shift_id" TEXT,
    "status" TEXT NOT NULL,
    "status_message" TEXT,
    "payment_id" TEXT,
    "initiated_by" TEXT,
    "initiated_at" TEXT NOT NULL,
    "settled_at" TEXT,
    "callback_payload" TEXT,
    "reconciled_by" TEXT,
    "reconciled_at" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_notices" (
    "id" TEXT NOT NULL,
    "title" TEXT NOT NULL,
    "body" TEXT NOT NULL,
    "posted_by" TEXT,
    "posted_by_name" TEXT,
    "posted_at" TEXT NOT NULL,
    "expires_on" TEXT,
    "audience_role" TEXT,
    "is_pinned" INTEGER NOT NULL DEFAULT 0,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_notifications" (
    "id" TEXT NOT NULL,
    "audience_role" TEXT,
    "audience_user_id" TEXT,
    "kind" TEXT NOT NULL,
    "title" TEXT NOT NULL,
    "body" TEXT,
    "entity" TEXT,
    "entity_id" TEXT,
    "read_at" TEXT,
    "read_by" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_number_sequences" (
    "id" TEXT NOT NULL,
    "branch_id" TEXT NOT NULL,
    "kind" TEXT NOT NULL,
    "last_number" INTEGER NOT NULL DEFAULT 0,
    "created_at" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_nursing_rounds" (
    "id" TEXT NOT NULL,
    "admission_id" TEXT NOT NULL,
    "visit_id" TEXT NOT NULL,
    "rounded_at" TEXT NOT NULL,
    "rounded_by" TEXT,
    "shift" TEXT,
    "observations" TEXT,
    "care_given" TEXT,
    "handover_notes" TEXT,
    "is_handover" INTEGER NOT NULL DEFAULT 0,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_operation_note_amendments" (
    "id" TEXT NOT NULL,
    "note_id" TEXT NOT NULL,
    "field" TEXT NOT NULL,
    "old_value" TEXT,
    "new_value" TEXT,
    "reason" TEXT NOT NULL,
    "amended_by" TEXT,
    "amended_at" TEXT NOT NULL,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_operation_notes" (
    "id" TEXT NOT NULL,
    "case_id" TEXT NOT NULL,
    "findings" TEXT NOT NULL,
    "procedure_performed" TEXT NOT NULL,
    "differs_from_planned" INTEGER NOT NULL DEFAULT 0,
    "implants" TEXT,
    "specimens" TEXT,
    "blood_loss_ml" INTEGER,
    "complications" TEXT,
    "post_op_instructions" TEXT,
    "written_by" TEXT,
    "written_at" TEXT NOT NULL,
    "amendment_count" INTEGER NOT NULL DEFAULT 0,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_package_items" (
    "id" TEXT NOT NULL,
    "package_id" TEXT NOT NULL,
    "item_type" TEXT NOT NULL,
    "item_id" TEXT NOT NULL,
    "description" TEXT NOT NULL,
    "quantity" INTEGER NOT NULL DEFAULT 1,
    "line_no" INTEGER NOT NULL DEFAULT 0,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_packages" (
    "id" TEXT NOT NULL,
    "code" TEXT NOT NULL,
    "name" TEXT NOT NULL,
    "description" TEXT,
    "price" INTEGER NOT NULL DEFAULT 0,
    "validity_days" INTEGER NOT NULL DEFAULT 0,
    "is_active" INTEGER NOT NULL DEFAULT 1,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_password_resets" (
    "id" TEXT NOT NULL,
    "user_id" TEXT NOT NULL,
    "token_hash" TEXT NOT NULL,
    "purpose" TEXT NOT NULL DEFAULT 'reset',
    "expires_at" TEXT NOT NULL,
    "used_at" TEXT,
    "requested_ip" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_patient_allergies" (
    "id" TEXT NOT NULL,
    "patient_id" TEXT NOT NULL,
    "allergy_type" TEXT NOT NULL DEFAULT 'drug',
    "medicine_id" TEXT,
    "substance" TEXT NOT NULL,
    "substance_key" TEXT NOT NULL,
    "reaction" TEXT,
    "severity" TEXT NOT NULL DEFAULT 'moderate',
    "noted_at" TEXT NOT NULL,
    "noted_by" TEXT,
    "notes" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_patient_package_usage" (
    "id" TEXT NOT NULL,
    "patient_package_id" TEXT NOT NULL,
    "visit_id" TEXT,
    "item_type" TEXT NOT NULL,
    "item_id" TEXT NOT NULL,
    "description" TEXT NOT NULL,
    "quantity" INTEGER NOT NULL DEFAULT 1,
    "used_at" TEXT NOT NULL,
    "used_by" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_patient_packages" (
    "id" TEXT NOT NULL,
    "patient_id" TEXT NOT NULL,
    "package_id" TEXT NOT NULL,
    "package_name" TEXT NOT NULL,
    "bill_id" TEXT,
    "price" INTEGER NOT NULL DEFAULT 0,
    "purchased_at" TEXT NOT NULL,
    "expires_on" TEXT,
    "status" TEXT NOT NULL DEFAULT 'active',
    "exited_at" TEXT,
    "exit_reason" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_patients" (
    "id" TEXT NOT NULL,
    "patient_no" TEXT NOT NULL,
    "full_name" TEXT NOT NULL,
    "sex" TEXT,
    "dob" TEXT,
    "age_years" INTEGER,
    "phone" TEXT,
    "address" TEXT,
    "next_of_kin_name" TEXT,
    "next_of_kin_phone" TEXT,
    "national_id" TEXT,
    "notes" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT, "occupation" TEXT, "marital_status" TEXT, "blood_group" TEXT, "patient_category" TEXT, "next_of_kin_relation" TEXT, "card_no" TEXT, "sms_opt_in" INTEGER NOT NULL DEFAULT 0, "photo_path" TEXT, "fingerprint_template" TEXT, "is_private" INTEGER NOT NULL DEFAULT 0, "merged_into_id" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_payer_invoices" (
    "id" TEXT NOT NULL,
    "invoice_no" TEXT NOT NULL,
    "payer_id" TEXT NOT NULL,
    "period_from" TEXT NOT NULL,
    "period_to" TEXT NOT NULL,
    "total_amount" INTEGER NOT NULL DEFAULT 0,
    "paid_amount" INTEGER NOT NULL DEFAULT 0,
    "claim_count" INTEGER NOT NULL DEFAULT 0,
    "status" TEXT NOT NULL DEFAULT 'draft',
    "issued_at" TEXT,
    "issued_by" TEXT,
    "due_on" TEXT,
    "settled_at" TEXT,
    "notes" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_payer_members" (
    "id" TEXT NOT NULL,
    "payer_id" TEXT NOT NULL,
    "scheme_id" TEXT,
    "patient_id" TEXT NOT NULL,
    "member_no" TEXT NOT NULL,
    "card_no" TEXT,
    "principal_member_id" TEXT,
    "relation" TEXT NOT NULL DEFAULT 'principal',
    "valid_from" TEXT,
    "valid_to" TEXT,
    "status" TEXT NOT NULL DEFAULT 'active',
    "cover_limit" INTEGER NOT NULL DEFAULT 0,
    "used_amount" INTEGER NOT NULL DEFAULT 0,
    "copay_percent" INTEGER,
    "copay_fixed" INTEGER,
    "notes" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_payer_schemes" (
    "id" TEXT NOT NULL,
    "payer_id" TEXT NOT NULL,
    "code" TEXT NOT NULL,
    "name" TEXT NOT NULL,
    "copay_percent" INTEGER,
    "copay_fixed" INTEGER,
    "cover_limit" INTEGER NOT NULL DEFAULT 0,
    "requires_preauth" INTEGER NOT NULL DEFAULT 0,
    "is_active" INTEGER NOT NULL DEFAULT 1,
    "notes" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_payers" (
    "id" TEXT NOT NULL,
    "code" TEXT NOT NULL,
    "name" TEXT NOT NULL,
    "payer_type" TEXT NOT NULL DEFAULT 'company',
    "contact_person" TEXT,
    "phone" TEXT,
    "email" TEXT,
    "address" TEXT,
    "tin" TEXT,
    "credit_limit" INTEGER NOT NULL DEFAULT 0,
    "requires_preauth" INTEGER NOT NULL DEFAULT 0,
    "copay_percent" INTEGER NOT NULL DEFAULT 0,
    "copay_fixed" INTEGER NOT NULL DEFAULT 0,
    "payment_terms_days" INTEGER NOT NULL DEFAULT 30,
    "is_active" INTEGER NOT NULL DEFAULT 1,
    "notes" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_payments" (
    "id" TEXT NOT NULL,
    "receipt_no" TEXT NOT NULL,
    "bill_id" TEXT NOT NULL,
    "amount" INTEGER NOT NULL,
    "method" TEXT NOT NULL DEFAULT 'cash',
    "tendered" INTEGER,
    "change_given" INTEGER,
    "shift_id" TEXT,
    "received_by" TEXT,
    "paid_at" TEXT NOT NULL,
    "note" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_pos_carts" (
    "id" TEXT NOT NULL,
    "label" TEXT,
    "held_by" TEXT NOT NULL,
    "shift_id" TEXT,
    "lines" TEXT NOT NULL,
    "total" INTEGER NOT NULL DEFAULT 0,
    "held_at" TEXT NOT NULL,
    "resumed_at" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_postnatal_visits" (
    "id" TEXT NOT NULL,
    "delivery_id" TEXT NOT NULL,
    "visit_id" TEXT NOT NULL,
    "patient_id" TEXT NOT NULL,
    "contact_date" TEXT NOT NULL,
    "day_since_delivery" INTEGER NOT NULL,
    "maternal_temp_c" REAL,
    "maternal_pulse" INTEGER,
    "maternal_bp" TEXT,
    "uterus" TEXT,
    "lochia" TEXT,
    "maternal_notes" TEXT,
    "newborn_weight_g" INTEGER,
    "newborn_feeding" TEXT,
    "cord" TEXT,
    "jaundice" INTEGER NOT NULL DEFAULT 0,
    "newborn_notes" TEXT,
    "family_planning" TEXT,
    "counselling_given" INTEGER NOT NULL DEFAULT 0,
    "counselling_notes" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_preauthorizations" (
    "id" TEXT NOT NULL,
    "preauth_no" TEXT NOT NULL,
    "payer_id" TEXT NOT NULL,
    "scheme_id" TEXT,
    "member_id" TEXT,
    "patient_id" TEXT NOT NULL,
    "visit_id" TEXT,
    "description" TEXT NOT NULL,
    "requested_amount" INTEGER NOT NULL DEFAULT 0,
    "approved_amount" INTEGER NOT NULL DEFAULT 0,
    "status" TEXT NOT NULL DEFAULT 'pending',
    "reference" TEXT,
    "requested_at" TEXT NOT NULL,
    "requested_by" TEXT,
    "decided_at" TEXT,
    "decided_by" TEXT,
    "valid_until" TEXT,
    "notes" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_pregnancies" (
    "id" TEXT NOT NULL,
    "patient_id" TEXT NOT NULL,
    "gravida" INTEGER NOT NULL,
    "para" INTEGER NOT NULL DEFAULT 0,
    "lmp" TEXT,
    "edd" TEXT NOT NULL,
    "edd_source" TEXT NOT NULL,
    "edd_scan_date" TEXT,
    "edd_revised_from" TEXT,
    "edd_revision_reason" TEXT,
    "edd_revised_at" TEXT,
    "high_risk" INTEGER NOT NULL DEFAULT 0,
    "risk_factors" TEXT,
    "blood_group" TEXT,
    "status" TEXT NOT NULL DEFAULT 'active',
    "closed_at" TEXT,
    "outcome_note" TEXT,
    "notes" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_prescription_items" (
    "id" TEXT NOT NULL,
    "prescription_id" TEXT NOT NULL,
    "medicine_id" TEXT NOT NULL,
    "medicine_name" TEXT NOT NULL,
    "quantity" INTEGER NOT NULL,
    "dose" TEXT,
    "frequency" TEXT,
    "duration" TEXT,
    "unit_price" INTEGER NOT NULL DEFAULT 0,
    "dispensed" INTEGER NOT NULL DEFAULT 0,
    "dispensed_quantity" INTEGER NOT NULL DEFAULT 0,
    "line_no" INTEGER NOT NULL DEFAULT 0,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_prescriptions" (
    "id" TEXT NOT NULL,
    "visit_id" TEXT NOT NULL,
    "patient_id" TEXT NOT NULL,
    "prescribed_by" TEXT,
    "prescribed_at" TEXT NOT NULL,
    "status" TEXT NOT NULL DEFAULT 'pending',
    "dispensed_at" TEXT,
    "dispensed_by" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_price_history" (
    "id" TEXT NOT NULL,
    "catalog" TEXT NOT NULL,
    "item_id" TEXT NOT NULL,
    "field" TEXT NOT NULL DEFAULT 'price',
    "old_price" INTEGER NOT NULL DEFAULT 0,
    "new_price" INTEGER NOT NULL DEFAULT 0,
    "reason" TEXT,
    "changed_at" TEXT NOT NULL,
    "changed_by" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_print_log" (
    "id" TEXT NOT NULL,
    "document" TEXT NOT NULL,
    "document_id" TEXT NOT NULL,
    "printer" TEXT,
    "is_duplicate" INTEGER NOT NULL DEFAULT 0,
    "printed_by" TEXT,
    "printed_at" TEXT NOT NULL,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_procedure_orders" (
    "id" TEXT NOT NULL,
    "visit_id" TEXT NOT NULL,
    "patient_id" TEXT NOT NULL,
    "procedure_id" TEXT NOT NULL,
    "procedure_name" TEXT NOT NULL,
    "ordered_by" TEXT,
    "ordered_at" TEXT NOT NULL,
    "performed_by" TEXT,
    "performed_at" TEXT,
    "status" TEXT NOT NULL DEFAULT 'ordered',
    "notes" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_procedures" (
    "id" TEXT NOT NULL,
    "name" TEXT NOT NULL,
    "price" INTEGER NOT NULL DEFAULT 0,
    "notes" TEXT,
    "is_active" INTEGER NOT NULL DEFAULT 1,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_purchase_order_items" (
    "id" TEXT NOT NULL,
    "purchase_order_id" TEXT NOT NULL,
    "medicine_id" TEXT NOT NULL,
    "medicine_name" TEXT NOT NULL,
    "quantity" INTEGER NOT NULL,
    "received_quantity" INTEGER NOT NULL DEFAULT 0,
    "unit_cost" INTEGER NOT NULL DEFAULT 0,
    "notes" TEXT,
    "line_no" INTEGER NOT NULL DEFAULT 0,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_purchase_orders" (
    "id" TEXT NOT NULL,
    "po_no" TEXT NOT NULL,
    "vendor_id" TEXT NOT NULL,
    "location_id" TEXT,
    "ordered_on" TEXT NOT NULL,
    "expected_on" TEXT,
    "status" TEXT NOT NULL DEFAULT 'draft',
    "total_amount" INTEGER NOT NULL DEFAULT 0,
    "approved_by" TEXT,
    "approved_at" TEXT,
    "cancelled_at" TEXT,
    "cancel_reason" TEXT,
    "notes" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_referrals" (
    "id" TEXT NOT NULL,
    "referral_no" TEXT NOT NULL,
    "direction" TEXT NOT NULL DEFAULT 'out',
    "patient_id" TEXT NOT NULL,
    "visit_id" TEXT,
    "facility_name" TEXT NOT NULL,
    "facility_contact" TEXT,
    "speciality" TEXT,
    "referred_by" TEXT,
    "referred_by_name" TEXT,
    "referred_at" TEXT NOT NULL,
    "reason" TEXT NOT NULL,
    "urgency" TEXT NOT NULL DEFAULT 'routine',
    "clinical_summary" TEXT,
    "status" TEXT NOT NULL DEFAULT 'pending',
    "outcome" TEXT,
    "closed_at" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_reminders" (
    "id" TEXT NOT NULL,
    "user_id" TEXT NOT NULL,
    "title" TEXT NOT NULL,
    "body" TEXT,
    "remind_at" TEXT NOT NULL,
    "done_at" TEXT,
    "entity" TEXT,
    "entity_id" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_screenings" (
    "id" TEXT NOT NULL,
    "visit_id" TEXT NOT NULL,
    "patient_id" TEXT NOT NULL,
    "screening_type" TEXT NOT NULL,
    "answers" TEXT,
    "outcome" TEXT NOT NULL DEFAULT 'negative',
    "notes" TEXT,
    "screened_at" TEXT NOT NULL,
    "screened_by" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_services" (
    "id" TEXT NOT NULL,
    "name" TEXT NOT NULL,
    "service_type" TEXT,
    "price" INTEGER NOT NULL DEFAULT 0,
    "notes" TEXT,
    "is_active" INTEGER NOT NULL DEFAULT 1,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_sessions" (
    "id" TEXT NOT NULL,
    "user_id" TEXT NOT NULL,
    "token_hash" TEXT NOT NULL,
    "client_name" TEXT,
    "ip" TEXT,
    "last_seen_at" TEXT NOT NULL,
    "expires_at" TEXT NOT NULL,
    "ended_at" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_settings" (
    "id" TEXT NOT NULL,
    "setting_key" TEXT NOT NULL,
    "setting_value" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_shifts" (
    "id" TEXT NOT NULL,
    "user_id" TEXT NOT NULL,
    "shift_type" TEXT NOT NULL,
    "business_date" TEXT NOT NULL,
    "opened_at" TEXT NOT NULL,
    "closed_at" TEXT,
    "opening_float" INTEGER NOT NULL DEFAULT 0,
    "counted_cash" INTEGER,
    "expected_cash" INTEGER,
    "difference" INTEGER,
    "close_note" TEXT,
    -- How long a supervisor let this till stay open past the end of its shift,
    -- and on whose authority. Both null on almost every row: see the cloud's
    -- 2026_12_18_000001_add_shift_extension migration, which this mirrors
    -- verbatim. A push carrying them into a table without them would fail.
    "extended_until" TEXT,
    "extended_by" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_sms_messages" (
    "id" TEXT NOT NULL,
    "to_phone" TEXT NOT NULL,
    "patient_id" TEXT,
    "body" TEXT NOT NULL,
    "kind" TEXT NOT NULL DEFAULT 'manual',
    "status" TEXT NOT NULL DEFAULT 'queued',
    "queued_at" TEXT NOT NULL,
    "send_after" TEXT,
    "sent_at" TEXT,
    "attempts" INTEGER NOT NULL DEFAULT 0,
    "provider_ref" TEXT,
    "error" TEXT,
    "entity_id" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_staff_schedules" (
    "id" TEXT NOT NULL,
    "user_id" TEXT NOT NULL,
    "weekday" INTEGER,
    "on_date" TEXT,
    "starts_at" TEXT NOT NULL,
    "ends_at" TEXT NOT NULL,
    "department" TEXT,
    "schedule_type" TEXT NOT NULL DEFAULT 'shift',
    "is_active" INTEGER NOT NULL DEFAULT 1,
    "notes" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_stock_batches" (
    "id" TEXT NOT NULL,
    "medicine_id" TEXT NOT NULL,
    "batch_no" TEXT,
    "expires_on" TEXT,
    "location_id" TEXT,
    "purchase_order_id" TEXT,
    "vendor_id" TEXT,
    "received_quantity" INTEGER NOT NULL DEFAULT 0,
    "unit_cost" INTEGER NOT NULL DEFAULT 0,
    "received_at" TEXT NOT NULL,
    "received_by" TEXT,
    "is_quarantined" INTEGER NOT NULL DEFAULT 0,
    "quarantine_reason" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_stock_count_items" (
    "id" TEXT NOT NULL,
    "stock_count_id" TEXT NOT NULL,
    "medicine_id" TEXT NOT NULL,
    "medicine_name" TEXT NOT NULL,
    "system_quantity" INTEGER NOT NULL DEFAULT 0,
    "counted_quantity" INTEGER NOT NULL DEFAULT 0,
    "variance" INTEGER NOT NULL DEFAULT 0,
    "unit_cost" INTEGER NOT NULL DEFAULT 0,
    "reason" TEXT,
    "counted_by" TEXT,
    "counted_at" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_stock_counts" (
    "id" TEXT NOT NULL,
    "count_no" TEXT NOT NULL,
    "location_id" TEXT,
    "status" TEXT NOT NULL DEFAULT 'open',
    "started_at" TEXT NOT NULL,
    "started_by" TEXT,
    "counted_at" TEXT,
    "approved_at" TEXT,
    "approved_by" TEXT,
    "line_count" INTEGER NOT NULL DEFAULT 0,
    "variance_quantity" INTEGER NOT NULL DEFAULT 0,
    "variance_value" INTEGER NOT NULL DEFAULT 0,
    "notes" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_stock_locations" (
    "id" TEXT NOT NULL,
    "code" TEXT NOT NULL,
    "name" TEXT NOT NULL,
    "location_type" TEXT NOT NULL DEFAULT 'main_store',
    "is_default" INTEGER NOT NULL DEFAULT 0,
    "is_active" INTEGER NOT NULL DEFAULT 1,
    "ward_id" TEXT,
    "notes" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_stock_movements" (
    "id" TEXT NOT NULL,
    "medicine_id" TEXT NOT NULL,
    "movement_type" TEXT NOT NULL,
    "quantity" INTEGER NOT NULL,
    "unit_cost" INTEGER NOT NULL DEFAULT 0,
    "supplier" TEXT,
    "reason" TEXT,
    "ref_id" TEXT,
    "ref_type" TEXT,
    "moved_at" TEXT NOT NULL,
    "moved_by" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT, "location_id" TEXT, "batch_id" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_stock_transfer_items" (
    "id" TEXT NOT NULL,
    "stock_transfer_id" TEXT NOT NULL,
    "medicine_id" TEXT NOT NULL,
    "medicine_name" TEXT NOT NULL,
    "batch_id" TEXT,
    "requested_quantity" INTEGER NOT NULL,
    "issued_quantity" INTEGER NOT NULL DEFAULT 0,
    "received_quantity" INTEGER NOT NULL DEFAULT 0,
    "notes" TEXT,
    "line_no" INTEGER NOT NULL DEFAULT 0,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_stock_transfers" (
    "id" TEXT NOT NULL,
    "transfer_no" TEXT NOT NULL,
    "from_location_id" TEXT NOT NULL,
    "to_location_id" TEXT NOT NULL,
    "status" TEXT NOT NULL DEFAULT 'ordered',
    "requested_by" TEXT,
    "requested_at" TEXT NOT NULL,
    "approved_by" TEXT,
    "approved_at" TEXT,
    "dispatched_by" TEXT,
    "dispatched_at" TEXT,
    "acknowledged_by" TEXT,
    "acknowledged_at" TEXT,
    "cancelled_at" TEXT,
    "cancel_reason" TEXT,
    "has_discrepancy" INTEGER NOT NULL DEFAULT 0,
    "notes" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_sync_state" (
    "id" TEXT NOT NULL,
    "branch_id" TEXT NOT NULL,
    "current_rev" INTEGER NOT NULL DEFAULT 0,
    "pushed_through" INTEGER NOT NULL DEFAULT 0,
    "pulled_through" INTEGER NOT NULL DEFAULT 0,
    "last_push_at" TEXT,
    "last_pull_at" TEXT,
    "last_success_at" TEXT,
    "last_error" TEXT,
    "last_error_at" TEXT,
    "created_at" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_theatre_cases" (
    "id" TEXT NOT NULL,
    "patient_id" TEXT NOT NULL,
    "visit_id" TEXT NOT NULL,
    "admission_id" TEXT,
    "theatre_id" TEXT NOT NULL,
    "procedure_order_id" TEXT,
    "procedure_id" TEXT,
    "planned_procedure" TEXT NOT NULL,
    "laterality" TEXT NOT NULL,
    "surgeon_id" TEXT,
    "anaesthetist_id" TEXT,
    "scrub_nurse_id" TEXT,
    "anaesthesia_type" TEXT NOT NULL,
    "priority" TEXT NOT NULL DEFAULT 'elective',
    "scheduled_start" TEXT NOT NULL,
    "scheduled_end" TEXT NOT NULL,
    "estimated_minutes" INTEGER NOT NULL,
    "status" TEXT NOT NULL DEFAULT 'booked',
    "actual_start" TEXT,
    "actual_end" TEXT,
    "charged_at" TEXT,
    "cancelled_at" TEXT,
    "cancelled_by" TEXT,
    "cancel_reason" TEXT,
    "postponed_at" TEXT,
    "postponed_by" TEXT,
    "postpone_reason" TEXT,
    "blood_request_id" TEXT,
    "notes" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_theatre_checklists" (
    "id" TEXT NOT NULL,
    "case_id" TEXT NOT NULL,
    "phase" TEXT NOT NULL,
    "item_code" TEXT NOT NULL,
    "answer" TEXT NOT NULL,
    "notes" TEXT,
    "completed_by" TEXT,
    "completed_at" TEXT NOT NULL,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_theatre_consents" (
    "id" TEXT NOT NULL,
    "case_id" TEXT NOT NULL,
    "consent_by" TEXT NOT NULL,
    "consenter_name" TEXT NOT NULL,
    "relationship" TEXT,
    "procedure_explained" TEXT NOT NULL,
    "risks_explained" INTEGER NOT NULL DEFAULT 0,
    "witnessed_by" TEXT,
    "consented_at" TEXT NOT NULL,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_theatre_counts" (
    "id" TEXT NOT NULL,
    "case_id" TEXT NOT NULL,
    "item" TEXT NOT NULL,
    "count_before" INTEGER NOT NULL,
    "count_after" INTEGER NOT NULL,
    "reconciled" INTEGER NOT NULL DEFAULT 0,
    "notes" TEXT,
    "counted_by" TEXT,
    "counted_at" TEXT NOT NULL,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_theatres" (
    "id" TEXT NOT NULL,
    "code" TEXT NOT NULL,
    "name" TEXT NOT NULL,
    "theatre_type" TEXT NOT NULL DEFAULT 'major',
    "is_active" INTEGER NOT NULL DEFAULT 1,
    "notes" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_transfusion_reactions" (
    "id" TEXT NOT NULL,
    "transfusion_id" TEXT NOT NULL,
    "onset" TEXT NOT NULL,
    "reaction_type" TEXT NOT NULL,
    "severity" TEXT NOT NULL,
    "action_taken" TEXT NOT NULL,
    "reported_by" TEXT,
    "reported_at" TEXT NOT NULL,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_transfusions" (
    "id" TEXT NOT NULL,
    "request_id" TEXT NOT NULL,
    "unit_id" TEXT NOT NULL,
    "patient_id" TEXT NOT NULL,
    "visit_id" TEXT NOT NULL,
    "status" TEXT NOT NULL DEFAULT 'issued',
    "issued_by" TEXT,
    "issued_at" TEXT NOT NULL,
    "administered_by" TEXT,
    "checked_by" TEXT,
    "started_at" TEXT,
    "completed_at" TEXT,
    "volume_transfused_ml" INTEGER,
    "observations" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_user_roles" (
    "id" TEXT NOT NULL,
    "user_id" TEXT NOT NULL,
    "role" TEXT NOT NULL,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_users" (
    "id" TEXT NOT NULL,
    "username" TEXT NOT NULL,
    "password_hash" TEXT NOT NULL,
    "full_name" TEXT NOT NULL,
    "phone" TEXT,
    "is_active" INTEGER NOT NULL DEFAULT 1,
    "failed_attempts" INTEGER NOT NULL DEFAULT 0,
    "locked_until" TEXT,
    "last_login_at" TEXT,
    "must_change_password" INTEGER NOT NULL DEFAULT 0,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    -- Added by the cloud's 2026_12_14_000001 migration, and LAST because an
    -- ALTER appends. `hms_users` is a shared synced table, so a pulled row
    -- carries this key: without the column the insert fails and the whole
    -- shared-table pull with it. It is an address for password links, never a
    -- credential, so SyncRedaction does not blank it.
    "email" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_vendor_bill_items" (
    "id" TEXT NOT NULL,
    "vendor_bill_id" TEXT NOT NULL,
    "account_id" TEXT NOT NULL,
    "account_code" TEXT NOT NULL,
    "description" TEXT NOT NULL,
    "amount" INTEGER NOT NULL DEFAULT 0,
    "line_no" INTEGER NOT NULL DEFAULT 0,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_vendor_bills" (
    "id" TEXT NOT NULL,
    "bill_no" TEXT NOT NULL,
    "vendor_ref" TEXT,
    "vendor_id" TEXT NOT NULL,
    "purchase_order_id" TEXT,
    "bill_date" TEXT NOT NULL,
    "due_on" TEXT NOT NULL,
    "total_amount" INTEGER NOT NULL DEFAULT 0,
    "paid_amount" INTEGER NOT NULL DEFAULT 0,
    "status" TEXT NOT NULL DEFAULT 'open',
    "memo" TEXT,
    "settled_at" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_vendors" (
    "id" TEXT NOT NULL,
    "code" TEXT NOT NULL,
    "name" TEXT NOT NULL,
    "contact_person" TEXT,
    "phone" TEXT,
    "email" TEXT,
    "address" TEXT,
    "tin" TEXT,
    "payment_terms_days" INTEGER NOT NULL DEFAULT 30,
    "bank_name" TEXT,
    "bank_account" TEXT,
    "is_active" INTEGER NOT NULL DEFAULT 1,
    "notes" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_visit_status_log" (
    "id" TEXT NOT NULL,
    "visit_id" TEXT NOT NULL,
    "from_status" TEXT,
    "status" TEXT NOT NULL,
    "changed_by" TEXT,
    "changed_at" TEXT NOT NULL,
    "note" TEXT,
    "is_manual" INTEGER NOT NULL DEFAULT 0,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_visits" (
    "id" TEXT NOT NULL,
    "visit_no" TEXT NOT NULL,
    "patient_id" TEXT NOT NULL,
    "type" TEXT NOT NULL,
    "status" TEXT NOT NULL DEFAULT 'registered',
    "doctor_id" TEXT,
    "admitted_at" TEXT,
    "discharged_at" TEXT,
    "complaint" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    -- The consultation the visit was opened for, what it cost, and whether that
    -- has to be cleared before a doctor may open it. Added by the cloud's
    -- 2026_12_15_000002_add_consultation_fee_to_visits, which says in as many
    -- words that this file must gain all three or a push carrying them meets a
    -- branch table with no such column. The fee is a SNAPSHOT for the reason
    -- bill items snapshot a unit price: raising the price tomorrow must not
    -- change what today's visit was gated on. `fee_required` defaults to 0 so
    -- visits that predate the gate are not retro-gated on upgrade day.
    "consultation_service_id" TEXT,
    "consultation_fee" INTEGER NOT NULL DEFAULT 0,
    "fee_required" INTEGER NOT NULL DEFAULT 0,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_vitals" (
    "id" TEXT NOT NULL,
    "visit_id" TEXT NOT NULL,
    "weight" REAL,
    "height" REAL,
    "bmi" REAL,
    "temperature" REAL,
    "bp_systolic" INTEGER,
    "bp_diastolic" INTEGER,
    "pulse" INTEGER,
    "resp_rate" INTEGER,
    "spo2" REAL,
    "blood_sugar" REAL,
    "notes" TEXT,
    "recorded_at" TEXT NOT NULL,
    "recorded_by" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT, "muac" REAL, "oedema" TEXT, "nutrition_status" TEXT, "nutrition_reason" TEXT, "triage_category" TEXT, "has_fever" INTEGER, "pv_bleeding" INTEGER,
    PRIMARY KEY ("id")
);

CREATE TABLE "hms_wards" (
    "id" TEXT NOT NULL,
    "code" TEXT NOT NULL,
    "name" TEXT NOT NULL,
    "ward_type" TEXT NOT NULL DEFAULT 'general',
    "sex_policy" TEXT,
    "floor" TEXT,
    "daily_rate" INTEGER NOT NULL DEFAULT 0,
    "is_active" INTEGER NOT NULL DEFAULT 1,
    "notes" TEXT,
    "branch_id" TEXT,
    "rev" INTEGER NOT NULL DEFAULT 0,
    "device_id" TEXT,
    "is_voided" INTEGER NOT NULL DEFAULT 0,
    "void_reason" TEXT,
    "voided_by" TEXT,
    "voided_at" TEXT,
    "created_at" TEXT NOT NULL,
    "created_by" TEXT,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT,
    PRIMARY KEY ("id")
);


CREATE INDEX "idx_hms_grant_branch" ON "hms_access_grants" ("branch_id", "granted_at");
CREATE INDEX "idx_hms_grant_live" ON "hms_access_grants" ("user_id", "expires_at");
CREATE INDEX "idx_hms_grant_rev" ON "hms_access_grants" ("branch_id", "rev");
CREATE INDEX "idx_hms_account_bank" ON "hms_accounts" ("branch_id", "is_bank");
CREATE INDEX "idx_hms_account_rev" ON "hms_accounts" ("branch_id", "rev");
CREATE INDEX "idx_hms_account_type" ON "hms_accounts" ("branch_id", "account_type");
CREATE UNIQUE INDEX "uq_hms_account_code" ON "hms_accounts" ("branch_id", "code");
CREATE INDEX "idx_hms_admission_bed" ON "hms_admissions" ("bed_id", "status");
CREATE INDEX "idx_hms_admission_board" ON "hms_admissions" ("branch_id", "status", "admitted_at");
CREATE INDEX "idx_hms_admission_patient" ON "hms_admissions" ("patient_id", "admitted_at");
CREATE INDEX "idx_hms_admission_rev" ON "hms_admissions" ("branch_id", "rev");
CREATE INDEX "idx_hms_admission_visit" ON "hms_admissions" ("visit_id");
CREATE UNIQUE INDEX "uq_hms_admission_no" ON "hms_admissions" ("branch_id", "admission_no");
CREATE INDEX "idx_hms_anc_contact" ON "hms_anc_visits" ("pregnancy_id", "contact_no");
CREATE INDEX "idx_hms_anc_report" ON "hms_anc_visits" ("branch_id", "contact_date");
CREATE INDEX "idx_hms_anc_rev" ON "hms_anc_visits" ("branch_id", "rev");
CREATE INDEX "idx_hms_anc_visit" ON "hms_anc_visits" ("visit_id");
CREATE INDEX "idx_hms_appt_diary" ON "hms_appointments" ("branch_id", "starts_at");
CREATE INDEX "idx_hms_appt_patient" ON "hms_appointments" ("patient_id", "starts_at");
CREATE INDEX "idx_hms_appt_rev" ON "hms_appointments" ("branch_id", "rev");
CREATE INDEX "idx_hms_appt_staff" ON "hms_appointments" ("staff_id", "starts_at");
CREATE INDEX "idx_hms_appt_status" ON "hms_appointments" ("branch_id", "status", "starts_at");
CREATE UNIQUE INDEX "uq_hms_appointment_no" ON "hms_appointments" ("branch_id", "appointment_no");
CREATE INDEX "idx_hms_approval_queue" ON "hms_approval_requests" ("branch_id", "status", "requested_at");
CREATE INDEX "idx_hms_approval_requester" ON "hms_approval_requests" ("requested_by");
CREATE INDEX "idx_hms_approval_rev" ON "hms_approval_requests" ("branch_id", "rev");
CREATE INDEX "idx_hms_approval_target" ON "hms_approval_requests" ("action", "entity_id");
CREATE UNIQUE INDEX "uq_hms_approval_no" ON "hms_approval_requests" ("branch_id", "request_no");
CREATE INDEX "idx_hms_assetservice_asset" ON "hms_asset_services" ("asset_id", "performed_on");
CREATE INDEX "idx_hms_assetservice_rev" ON "hms_asset_services" ("branch_id", "rev");
CREATE INDEX "idx_hms_asset_due" ON "hms_assets" ("branch_id", "next_service_on");
CREATE INDEX "idx_hms_asset_rev" ON "hms_assets" ("branch_id", "rev");
CREATE INDEX "idx_hms_asset_status" ON "hms_assets" ("branch_id", "status");
CREATE UNIQUE INDEX "uq_hms_asset_no" ON "hms_assets" ("branch_id", "asset_no");
CREATE INDEX "idx_hms_audit_entity" ON "hms_audit_log" ("entity", "entity_id");
CREATE INDEX "idx_hms_audit_rev" ON "hms_audit_log" ("branch_id", "rev");
CREATE INDEX "idx_hms_audit_user" ON "hms_audit_log" ("user_id");
CREATE INDEX "idx_hms_audit_when" ON "hms_audit_log" ("branch_id", "created_at");
CREATE INDEX "idx_hms_bank_account_date" ON "hms_bank_transactions" ("branch_id", "account_id", "txn_date");
CREATE INDEX "idx_hms_bank_bill" ON "hms_bank_transactions" ("vendor_bill_id");
CREATE INDEX "idx_hms_bank_reconciled" ON "hms_bank_transactions" ("branch_id", "reconciled_at");
CREATE INDEX "idx_hms_bank_rev" ON "hms_bank_transactions" ("branch_id", "rev");
CREATE INDEX "idx_hms_bedassign_admission" ON "hms_bed_assignments" ("admission_id", "from_at");
CREATE INDEX "idx_hms_bedassign_bed" ON "hms_bed_assignments" ("bed_id", "to_at");
CREATE INDEX "idx_hms_bedassign_rev" ON "hms_bed_assignments" ("branch_id", "rev");
CREATE INDEX "idx_hms_bed_rev" ON "hms_beds" ("branch_id", "rev");
CREATE INDEX "idx_hms_bed_ward" ON "hms_beds" ("ward_id", "is_active");
CREATE UNIQUE INDEX "uq_hms_bed_no" ON "hms_beds" ("branch_id", "ward_id", "bed_no");
CREATE INDEX "idx_hms_billitem_bill" ON "hms_bill_items" ("bill_id");
CREATE INDEX "idx_hms_billitem_item" ON "hms_bill_items" ("item_type", "item_id");
CREATE INDEX "idx_hms_billitem_line" ON "hms_bill_items" ("bill_id", "line_no");
CREATE INDEX "idx_hms_billitem_rev" ON "hms_bill_items" ("branch_id", "rev");
CREATE INDEX "idx_hms_billitem_source" ON "hms_bill_items" ("source_id");
CREATE INDEX "idx_hms_bill_patient" ON "hms_bills" ("patient_id");
CREATE INDEX "idx_hms_bill_rev" ON "hms_bills" ("branch_id", "rev");
CREATE INDEX "idx_hms_bill_status" ON "hms_bills" ("branch_id", "status", "created_at");
CREATE INDEX "idx_hms_bill_visit" ON "hms_bills" ("visit_id");
CREATE UNIQUE INDEX "uq_hms_bill_no" ON "hms_bills" ("branch_id", "bill_no");
CREATE INDEX "idx_hms_birth_patient" ON "hms_births" ("patient_id");
CREATE INDEX "idx_hms_birth_report" ON "hms_births" ("branch_id", "birth_at", "outcome");
CREATE INDEX "idx_hms_birth_rev" ON "hms_births" ("branch_id", "rev");
CREATE UNIQUE INDEX "uq_hms_birth_order" ON "hms_births" ("delivery_id", "birth_order");
CREATE INDEX "idx_hms_bb_price_rev" ON "hms_blood_component_prices" ("branch_id", "rev");
CREATE UNIQUE INDEX "uq_hms_bb_price_component" ON "hms_blood_component_prices" ("branch_id", "component");
CREATE INDEX "idx_hms_bb_donation_decision" ON "hms_blood_donations" ("branch_id", "release_decision");
CREATE INDEX "idx_hms_bb_donation_donor" ON "hms_blood_donations" ("donor_id", "collected_at");
CREATE INDEX "idx_hms_bb_donation_rev" ON "hms_blood_donations" ("branch_id", "rev");
CREATE INDEX "idx_hms_bb_donor_active" ON "hms_blood_donors" ("branch_id", "is_active");
CREATE INDEX "idx_hms_bb_donor_group" ON "hms_blood_donors" ("branch_id", "blood_group");
CREATE INDEX "idx_hms_bb_donor_rev" ON "hms_blood_donors" ("branch_id", "rev");
CREATE UNIQUE INDEX "uq_hms_bb_donor_no" ON "hms_blood_donors" ("branch_id", "donor_no");
CREATE INDEX "idx_hms_bb_request_patient" ON "hms_blood_requests" ("patient_id");
CREATE INDEX "idx_hms_bb_request_queue" ON "hms_blood_requests" ("branch_id", "status", "urgency", "required_by");
CREATE INDEX "idx_hms_bb_request_rev" ON "hms_blood_requests" ("branch_id", "rev");
CREATE INDEX "idx_hms_bb_request_visit" ON "hms_blood_requests" ("visit_id");
CREATE INDEX "idx_hms_bb_unit_donation" ON "hms_blood_units" ("donation_id");
CREATE INDEX "idx_hms_bb_unit_expiry" ON "hms_blood_units" ("branch_id", "status", "expires_on");
CREATE INDEX "idx_hms_bb_unit_fridge" ON "hms_blood_units" ("branch_id", "component", "blood_group", "status");
CREATE INDEX "idx_hms_bb_unit_reserved" ON "hms_blood_units" ("reserved_for_request_id");
CREATE INDEX "idx_hms_bb_unit_rev" ON "hms_blood_units" ("branch_id", "rev");
CREATE UNIQUE INDEX "uq_hms_bb_unit_no" ON "hms_blood_units" ("branch_id", "unit_no");
CREATE INDEX "idx_hms_branch_rev" ON "hms_branches" ("branch_id", "rev");
CREATE UNIQUE INDEX "uq_hms_branch_code" ON "hms_branches" ("code");
CREATE UNIQUE INDEX "uq_hms_branch_sync_key" ON "hms_branches" ("sync_key_hash");
CREATE INDEX "idx_hms_claim_bill" ON "hms_claims" ("bill_id");
CREATE INDEX "idx_hms_claim_invoice" ON "hms_claims" ("payer_invoice_id");
CREATE INDEX "idx_hms_claim_payer" ON "hms_claims" ("payer_id", "status");
CREATE INDEX "idx_hms_claim_queue" ON "hms_claims" ("branch_id", "status", "created_at");
CREATE INDEX "idx_hms_claim_rev" ON "hms_claims" ("branch_id", "rev");
CREATE UNIQUE INDEX "uq_hms_claim_no" ON "hms_claims" ("branch_id", "claim_no");
CREATE INDEX "idx_hms_consult_doctor" ON "hms_consultations" ("doctor_id", "started_at");
CREATE INDEX "idx_hms_consult_rev" ON "hms_consultations" ("branch_id", "rev");
CREATE INDEX "idx_hms_consult_visit" ON "hms_consultations" ("visit_id");
CREATE INDEX "idx_hms_bb_xm_request" ON "hms_crossmatches" ("request_id");
CREATE INDEX "idx_hms_bb_xm_rev" ON "hms_crossmatches" ("branch_id", "rev");
CREATE INDEX "idx_hms_bb_xm_unit" ON "hms_crossmatches" ("unit_id", "result");
CREATE INDEX "idx_hms_delivery_admission" ON "hms_deliveries" ("admission_id");
CREATE INDEX "idx_hms_delivery_pregnancy" ON "hms_deliveries" ("pregnancy_id");
CREATE INDEX "idx_hms_delivery_report" ON "hms_deliveries" ("branch_id", "mode", "delivered_at");
CREATE INDEX "idx_hms_delivery_rev" ON "hms_deliveries" ("branch_id", "rev");
CREATE INDEX "idx_hms_dhis2_connection_rev" ON "hms_dhis2_connections" ("branch_id", "rev");
CREATE UNIQUE INDEX "uq_hms_dhis2_connection" ON "hms_dhis2_connections" ("branch_id");
CREATE INDEX "idx_hms_dhis2_dataset_rev" ON "hms_dhis2_datasets" ("branch_id", "rev");
CREATE UNIQUE INDEX "uq_hms_dhis2_dataset_code" ON "hms_dhis2_datasets" ("branch_id", "code");
CREATE INDEX "idx_hms_dhis2_element_dataset" ON "hms_dhis2_elements" ("dataset_id");
CREATE INDEX "idx_hms_dhis2_element_rev" ON "hms_dhis2_elements" ("branch_id", "rev");
CREATE UNIQUE INDEX "uq_hms_dhis2_element" ON "hms_dhis2_elements" ("branch_id", "dataset_id", "dhis2_element_uid", "category_option_combo_uid");
CREATE INDEX "idx_hms_dhis2_value_report" ON "hms_dhis2_report_values" ("report_id");
CREATE INDEX "idx_hms_dhis2_value_rev" ON "hms_dhis2_report_values" ("branch_id", "rev");
CREATE UNIQUE INDEX "uq_hms_dhis2_value" ON "hms_dhis2_report_values" ("report_id", "element_id");
CREATE INDEX "idx_hms_dhis2_report_period" ON "hms_dhis2_reports" ("branch_id", "dataset_id", "period");
CREATE INDEX "idx_hms_dhis2_report_rev" ON "hms_dhis2_reports" ("branch_id", "rev");
CREATE INDEX "idx_hms_dhis2_report_status" ON "hms_dhis2_reports" ("branch_id", "status");
CREATE INDEX "idx_hms_diagnosis_code" ON "hms_diagnoses" ("branch_id", "icd10_code");
CREATE INDEX "idx_hms_diagnosis_patient" ON "hms_diagnoses" ("patient_id");
CREATE INDEX "idx_hms_diagnosis_rev" ON "hms_diagnoses" ("branch_id", "rev");
CREATE INDEX "idx_hms_diagnosis_visit" ON "hms_diagnoses" ("visit_id");
CREATE INDEX "idx_hms_expense_category" ON "hms_expenses" ("category");
CREATE INDEX "idx_hms_expense_date" ON "hms_expenses" ("branch_id", "spent_on");
CREATE INDEX "idx_hms_expense_rev" ON "hms_expenses" ("branch_id", "rev");
CREATE INDEX "idx_hms_expense_shift" ON "hms_expenses" ("paid_from_shift_id");
CREATE INDEX "idx_hms_followup_due" ON "hms_followups" ("branch_id", "status", "due_on");
CREATE INDEX "idx_hms_followup_patient" ON "hms_followups" ("patient_id");
CREATE INDEX "idx_hms_followup_rev" ON "hms_followups" ("branch_id", "rev");
CREATE INDEX "idx_hms_icd10_active" ON "hms_icd10_codes" ("branch_id", "is_active");
CREATE INDEX "idx_hms_icd10_chapter" ON "hms_icd10_codes" ("branch_id", "chapter");
CREATE INDEX "idx_hms_icd10_rev" ON "hms_icd10_codes" ("branch_id", "rev");
CREATE UNIQUE INDEX "uq_hms_icd10_code" ON "hms_icd10_codes" ("branch_id", "code");
CREATE INDEX "idx_hms_imaging_mod_active" ON "hms_imaging_modalities" ("branch_id", "is_active");
CREATE INDEX "idx_hms_imaging_mod_rev" ON "hms_imaging_modalities" ("branch_id", "rev");
CREATE INDEX "idx_hms_imaging_mod_service" ON "hms_imaging_modalities" ("service_id");
CREATE INDEX "idx_hms_imaging_queue" ON "hms_imaging_orders" ("branch_id", "status", "requested_at");
CREATE INDEX "idx_hms_imaging_rev" ON "hms_imaging_orders" ("branch_id", "rev");
CREATE INDEX "idx_hms_imaging_visit" ON "hms_imaging_orders" ("visit_id");
CREATE INDEX "idx_hms_imaging_report_order" ON "hms_imaging_reports" ("order_id", "version");
CREATE INDEX "idx_hms_imaging_report_rev" ON "hms_imaging_reports" ("branch_id", "rev");
CREATE INDEX "idx_hms_journal_date" ON "hms_journal_entries" ("branch_id", "entry_date");
CREATE INDEX "idx_hms_journal_rev" ON "hms_journal_entries" ("branch_id", "rev");
CREATE INDEX "idx_hms_journal_source" ON "hms_journal_entries" ("source_type", "source_id");
CREATE UNIQUE INDEX "uq_hms_journal_no" ON "hms_journal_entries" ("branch_id", "entry_no");
CREATE INDEX "idx_hms_jline_account" ON "hms_journal_lines" ("account_id");
CREATE INDEX "idx_hms_jline_entry" ON "hms_journal_lines" ("journal_entry_id");
CREATE INDEX "idx_hms_jline_rev" ON "hms_journal_lines" ("branch_id", "rev");
CREATE INDEX "idx_hms_lab_queue" ON "hms_lab_orders" ("branch_id", "status", "ordered_at");
CREATE INDEX "idx_hms_lab_rev" ON "hms_lab_orders" ("branch_id", "rev");
CREATE INDEX "idx_hms_lab_visit" ON "hms_lab_orders" ("visit_id");
CREATE INDEX "idx_hms_labres_order" ON "hms_lab_results" ("lab_order_id");
CREATE INDEX "idx_hms_labres_rev" ON "hms_lab_results" ("branch_id", "rev");
CREATE INDEX "idx_hms_labfield_rev" ON "hms_lab_test_fields" ("branch_id", "rev");
CREATE INDEX "idx_hms_labfield_test" ON "hms_lab_test_fields" ("lab_test_id", "sort_order");
CREATE INDEX "idx_hms_labtest_active" ON "hms_lab_tests" ("branch_id", "is_active");
CREATE INDEX "idx_hms_labtest_rev" ON "hms_lab_tests" ("branch_id", "rev");
CREATE INDEX "idx_hms_leave_queue" ON "hms_leave_requests" ("branch_id", "status", "from_date");
CREATE INDEX "idx_hms_leave_rev" ON "hms_leave_requests" ("branch_id", "rev");
CREATE INDEX "idx_hms_leave_user" ON "hms_leave_requests" ("user_id", "from_date");
CREATE INDEX "idx_hms_mar_admission" ON "hms_medication_administrations" ("admission_id", "due_at");
CREATE INDEX "idx_hms_mar_due" ON "hms_medication_administrations" ("branch_id", "status", "due_at");
CREATE INDEX "idx_hms_mar_item" ON "hms_medication_administrations" ("prescription_item_id");
CREATE INDEX "idx_hms_mar_rev" ON "hms_medication_administrations" ("branch_id", "rev");
CREATE INDEX "idx_hms_medicine_active" ON "hms_medicines" ("branch_id", "is_active");
CREATE INDEX "idx_hms_medicine_name" ON "hms_medicines" ("name");
CREATE INDEX "idx_hms_medicine_rev" ON "hms_medicines" ("branch_id", "rev");
CREATE INDEX "idx_hms_messageread_rev" ON "hms_message_reads" ("branch_id", "rev");
CREATE INDEX "idx_hms_messageread_user" ON "hms_message_reads" ("user_id");
CREATE UNIQUE INDEX "uq_hms_message_read" ON "hms_message_reads" ("message_id", "user_id");
CREATE INDEX "idx_hms_message_inbox" ON "hms_messages" ("to_user_id", "sent_at");
CREATE INDEX "idx_hms_message_outbox" ON "hms_messages" ("from_user_id", "sent_at");
CREATE INDEX "idx_hms_message_rev" ON "hms_messages" ("branch_id", "rev");
CREATE INDEX "idx_hms_message_role" ON "hms_messages" ("to_role", "sent_at");
CREATE INDEX "idx_hms_momo_prov_active" ON "hms_momo_providers" ("branch_id", "provider", "is_active");
CREATE INDEX "idx_hms_momo_prov_rev" ON "hms_momo_providers" ("branch_id", "rev");
CREATE UNIQUE INDEX "uq_hms_momo_callback" ON "hms_momo_providers" ("callback_token_hash");
CREATE INDEX "idx_hms_momo_bill" ON "hms_momo_transactions" ("bill_id", "status");
CREATE INDEX "idx_hms_momo_external" ON "hms_momo_transactions" ("external_reference");
CREATE INDEX "idx_hms_momo_provider_when" ON "hms_momo_transactions" ("branch_id", "provider", "initiated_at");
CREATE INDEX "idx_hms_momo_status_when" ON "hms_momo_transactions" ("branch_id", "status", "initiated_at");
CREATE INDEX "idx_hms_momo_tx_rev" ON "hms_momo_transactions" ("branch_id", "rev");
CREATE UNIQUE INDEX "uq_hms_momo_client_key" ON "hms_momo_transactions" ("client_key");
CREATE UNIQUE INDEX "uq_hms_momo_ref" ON "hms_momo_transactions" ("our_reference");
CREATE INDEX "idx_hms_notice_board" ON "hms_notices" ("branch_id", "posted_at");
CREATE INDEX "idx_hms_notice_expiry" ON "hms_notices" ("branch_id", "expires_on");
CREATE INDEX "idx_hms_notice_rev" ON "hms_notices" ("branch_id", "rev");
CREATE INDEX "idx_hms_notif_rev" ON "hms_notifications" ("branch_id", "rev");
CREATE INDEX "idx_hms_notif_role" ON "hms_notifications" ("audience_role");
CREATE INDEX "idx_hms_notif_unread" ON "hms_notifications" ("branch_id", "read_at");
CREATE UNIQUE INDEX "uq_hms_sequence" ON "hms_number_sequences" ("branch_id", "kind");
CREATE INDEX "idx_hms_round_admission" ON "hms_nursing_rounds" ("admission_id", "rounded_at");
CREATE INDEX "idx_hms_round_branch" ON "hms_nursing_rounds" ("branch_id", "rounded_at");
CREATE INDEX "idx_hms_round_rev" ON "hms_nursing_rounds" ("branch_id", "rev");
CREATE INDEX "idx_hms_opnote_amend_note" ON "hms_operation_note_amendments" ("note_id");
CREATE INDEX "idx_hms_opnote_amend_rev" ON "hms_operation_note_amendments" ("branch_id", "rev");
CREATE INDEX "idx_hms_opnote_case" ON "hms_operation_notes" ("case_id");
CREATE INDEX "idx_hms_opnote_differs" ON "hms_operation_notes" ("branch_id", "differs_from_planned");
CREATE INDEX "idx_hms_opnote_rev" ON "hms_operation_notes" ("branch_id", "rev");
CREATE INDEX "idx_hms_packageitem_item" ON "hms_package_items" ("item_type", "item_id");
CREATE INDEX "idx_hms_packageitem_line" ON "hms_package_items" ("package_id", "line_no");
CREATE INDEX "idx_hms_packageitem_package" ON "hms_package_items" ("package_id");
CREATE INDEX "idx_hms_packageitem_rev" ON "hms_package_items" ("branch_id", "rev");
CREATE INDEX "idx_hms_package_active" ON "hms_packages" ("branch_id", "is_active");
CREATE INDEX "idx_hms_package_rev" ON "hms_packages" ("branch_id", "rev");
CREATE UNIQUE INDEX "uq_hms_package_code" ON "hms_packages" ("branch_id", "code");
CREATE INDEX "idx_hms_reset_user" ON "hms_password_resets" ("user_id", "used_at");
CREATE UNIQUE INDEX "uq_hms_reset_token" ON "hms_password_resets" ("token_hash");
CREATE INDEX "idx_hms_allergy_check" ON "hms_patient_allergies" ("patient_id", "substance_key");
CREATE INDEX "idx_hms_allergy_medicine" ON "hms_patient_allergies" ("medicine_id");
CREATE INDEX "idx_hms_allergy_patient" ON "hms_patient_allergies" ("patient_id");
CREATE INDEX "idx_hms_allergy_rev" ON "hms_patient_allergies" ("branch_id", "rev");
CREATE INDEX "idx_hms_pkgusage_package" ON "hms_patient_package_usage" ("patient_package_id");
CREATE INDEX "idx_hms_pkgusage_rev" ON "hms_patient_package_usage" ("branch_id", "rev");
CREATE INDEX "idx_hms_pkgusage_visit" ON "hms_patient_package_usage" ("visit_id");
CREATE INDEX "idx_hms_patientpkg_patient" ON "hms_patient_packages" ("patient_id", "status");
CREATE INDEX "idx_hms_patientpkg_rev" ON "hms_patient_packages" ("branch_id", "rev");
CREATE INDEX "idx_hms_patientpkg_status" ON "hms_patient_packages" ("branch_id", "status");
CREATE INDEX "idx_hms_patient_name" ON "hms_patients" ("full_name");
CREATE INDEX "idx_hms_patient_phone" ON "hms_patients" ("phone");
CREATE INDEX "idx_hms_patient_rev" ON "hms_patients" ("branch_id", "rev");
CREATE UNIQUE INDEX "uq_hms_patient_no" ON "hms_patients" ("branch_id", "patient_no");
CREATE INDEX "idx_hms_payer_invoice_payer" ON "hms_payer_invoices" ("payer_id", "status");
CREATE INDEX "idx_hms_payer_invoice_rev" ON "hms_payer_invoices" ("branch_id", "rev");
CREATE UNIQUE INDEX "uq_hms_payer_invoice_no" ON "hms_payer_invoices" ("branch_id", "invoice_no");
CREATE INDEX "idx_hms_member_patient" ON "hms_payer_members" ("patient_id", "status");
CREATE INDEX "idx_hms_member_principal" ON "hms_payer_members" ("principal_member_id");
CREATE INDEX "idx_hms_member_rev" ON "hms_payer_members" ("branch_id", "rev");
CREATE UNIQUE INDEX "uq_hms_member_no" ON "hms_payer_members" ("branch_id", "payer_id", "member_no");
CREATE INDEX "idx_hms_scheme_payer" ON "hms_payer_schemes" ("payer_id", "is_active");
CREATE INDEX "idx_hms_scheme_rev" ON "hms_payer_schemes" ("branch_id", "rev");
CREATE UNIQUE INDEX "uq_hms_scheme_code" ON "hms_payer_schemes" ("branch_id", "payer_id", "code");
CREATE INDEX "idx_hms_payer_active" ON "hms_payers" ("branch_id", "is_active");
CREATE INDEX "idx_hms_payer_rev" ON "hms_payers" ("branch_id", "rev");
CREATE UNIQUE INDEX "uq_hms_payer_code" ON "hms_payers" ("branch_id", "code");
CREATE INDEX "idx_hms_payment_bill" ON "hms_payments" ("bill_id");
CREATE INDEX "idx_hms_payment_rev" ON "hms_payments" ("branch_id", "rev");
CREATE INDEX "idx_hms_payment_shift" ON "hms_payments" ("shift_id");
CREATE INDEX "idx_hms_payment_when" ON "hms_payments" ("branch_id", "paid_at");
CREATE UNIQUE INDEX "uq_hms_receipt_no" ON "hms_payments" ("branch_id", "receipt_no");
CREATE INDEX "idx_hms_cart_open" ON "hms_pos_carts" ("branch_id", "held_by", "resumed_at");
CREATE INDEX "idx_hms_pnc_delivery" ON "hms_postnatal_visits" ("delivery_id", "day_since_delivery");
CREATE INDEX "idx_hms_pnc_report" ON "hms_postnatal_visits" ("branch_id", "contact_date");
CREATE INDEX "idx_hms_pnc_rev" ON "hms_postnatal_visits" ("branch_id", "rev");
CREATE INDEX "idx_hms_pnc_visit" ON "hms_postnatal_visits" ("visit_id");
CREATE INDEX "idx_hms_preauth_patient" ON "hms_preauthorizations" ("patient_id");
CREATE INDEX "idx_hms_preauth_queue" ON "hms_preauthorizations" ("branch_id", "status", "requested_at");
CREATE INDEX "idx_hms_preauth_rev" ON "hms_preauthorizations" ("branch_id", "rev");
CREATE INDEX "idx_hms_preauth_visit" ON "hms_preauthorizations" ("visit_id");
CREATE UNIQUE INDEX "uq_hms_preauth_no" ON "hms_preauthorizations" ("branch_id", "preauth_no");
CREATE INDEX "idx_hms_pregnancy_patient" ON "hms_pregnancies" ("patient_id", "status");
CREATE INDEX "idx_hms_pregnancy_register" ON "hms_pregnancies" ("branch_id", "status", "edd");
CREATE INDEX "idx_hms_pregnancy_rev" ON "hms_pregnancies" ("branch_id", "rev");
CREATE INDEX "idx_hms_prescitem_line" ON "hms_prescription_items" ("prescription_id", "line_no");
CREATE INDEX "idx_hms_prescitem_med" ON "hms_prescription_items" ("medicine_id");
CREATE INDEX "idx_hms_prescitem_presc" ON "hms_prescription_items" ("prescription_id");
CREATE INDEX "idx_hms_prescitem_rev" ON "hms_prescription_items" ("branch_id", "rev");
CREATE INDEX "idx_hms_presc_queue" ON "hms_prescriptions" ("branch_id", "status");
CREATE INDEX "idx_hms_presc_rev" ON "hms_prescriptions" ("branch_id", "rev");
CREATE INDEX "idx_hms_presc_visit" ON "hms_prescriptions" ("visit_id");
CREATE INDEX "idx_hms_price_item" ON "hms_price_history" ("catalog", "item_id", "changed_at");
CREATE INDEX "idx_hms_price_rev" ON "hms_price_history" ("branch_id", "rev");
CREATE INDEX "idx_hms_print_doc" ON "hms_print_log" ("document", "document_id");
CREATE INDEX "idx_hms_print_rev" ON "hms_print_log" ("branch_id", "rev");
CREATE INDEX "idx_hms_proc_queue" ON "hms_procedure_orders" ("branch_id", "status", "ordered_at");
CREATE INDEX "idx_hms_proc_rev" ON "hms_procedure_orders" ("branch_id", "rev");
CREATE INDEX "idx_hms_proc_visit" ON "hms_procedure_orders" ("visit_id");
CREATE INDEX "idx_hms_procedure_active" ON "hms_procedures" ("branch_id", "is_active");
CREATE INDEX "idx_hms_procedure_rev" ON "hms_procedures" ("branch_id", "rev");
CREATE INDEX "idx_hms_poitem_line" ON "hms_purchase_order_items" ("purchase_order_id", "line_no");
CREATE INDEX "idx_hms_poitem_medicine" ON "hms_purchase_order_items" ("medicine_id");
CREATE INDEX "idx_hms_poitem_po" ON "hms_purchase_order_items" ("purchase_order_id");
CREATE INDEX "idx_hms_poitem_rev" ON "hms_purchase_order_items" ("branch_id", "rev");
CREATE INDEX "idx_hms_po_queue" ON "hms_purchase_orders" ("branch_id", "status", "ordered_on");
CREATE INDEX "idx_hms_po_rev" ON "hms_purchase_orders" ("branch_id", "rev");
CREATE INDEX "idx_hms_po_vendor" ON "hms_purchase_orders" ("vendor_id");
CREATE UNIQUE INDEX "uq_hms_po_no" ON "hms_purchase_orders" ("branch_id", "po_no");
CREATE INDEX "idx_hms_referral_list" ON "hms_referrals" ("branch_id", "direction", "referred_at");
CREATE INDEX "idx_hms_referral_patient" ON "hms_referrals" ("patient_id");
CREATE INDEX "idx_hms_referral_rev" ON "hms_referrals" ("branch_id", "rev");
CREATE UNIQUE INDEX "uq_hms_referral_no" ON "hms_referrals" ("branch_id", "referral_no");
CREATE INDEX "idx_hms_reminder_due" ON "hms_reminders" ("user_id", "remind_at");
CREATE INDEX "idx_hms_reminder_rev" ON "hms_reminders" ("branch_id", "rev");
CREATE INDEX "idx_hms_screening_patient" ON "hms_screenings" ("patient_id");
CREATE INDEX "idx_hms_screening_report" ON "hms_screenings" ("branch_id", "screening_type", "screened_at");
CREATE INDEX "idx_hms_screening_rev" ON "hms_screenings" ("branch_id", "rev");
CREATE INDEX "idx_hms_screening_visit" ON "hms_screenings" ("visit_id");
CREATE INDEX "idx_hms_service_active" ON "hms_services" ("branch_id", "is_active");
CREATE INDEX "idx_hms_service_rev" ON "hms_services" ("branch_id", "rev");
CREATE INDEX "idx_hms_session_user" ON "hms_sessions" ("user_id", "ended_at");
CREATE UNIQUE INDEX "uq_hms_session_token" ON "hms_sessions" ("token_hash");
CREATE INDEX "idx_hms_setting_rev" ON "hms_settings" ("branch_id", "rev");
CREATE UNIQUE INDEX "uq_hms_setting_key" ON "hms_settings" ("branch_id", "setting_key");
CREATE INDEX "idx_hms_shift_day" ON "hms_shifts" ("branch_id", "business_date", "shift_type");
CREATE INDEX "idx_hms_shift_rev" ON "hms_shifts" ("branch_id", "rev");
CREATE INDEX "idx_hms_shift_user" ON "hms_shifts" ("user_id", "closed_at");
CREATE INDEX "idx_hms_sms_patient" ON "hms_sms_messages" ("patient_id");
CREATE INDEX "idx_hms_sms_queue" ON "hms_sms_messages" ("branch_id", "status", "send_after");
CREATE INDEX "idx_hms_sms_rev" ON "hms_sms_messages" ("branch_id", "rev");
CREATE INDEX "idx_hms_rota_date" ON "hms_staff_schedules" ("branch_id", "on_date");
CREATE INDEX "idx_hms_rota_rev" ON "hms_staff_schedules" ("branch_id", "rev");
CREATE INDEX "idx_hms_rota_user" ON "hms_staff_schedules" ("branch_id", "user_id");
CREATE INDEX "idx_hms_rota_weekday" ON "hms_staff_schedules" ("branch_id", "weekday");
CREATE INDEX "idx_hms_batch_expiry" ON "hms_stock_batches" ("branch_id", "expires_on");
CREATE INDEX "idx_hms_batch_fefo" ON "hms_stock_batches" ("medicine_id", "expires_on");
CREATE INDEX "idx_hms_batch_location" ON "hms_stock_batches" ("location_id");
CREATE INDEX "idx_hms_batch_rev" ON "hms_stock_batches" ("branch_id", "rev");
CREATE INDEX "idx_hms_countitem_count" ON "hms_stock_count_items" ("stock_count_id");
CREATE INDEX "idx_hms_countitem_medicine" ON "hms_stock_count_items" ("medicine_id");
CREATE INDEX "idx_hms_countitem_rev" ON "hms_stock_count_items" ("branch_id", "rev");
CREATE INDEX "idx_hms_count_queue" ON "hms_stock_counts" ("branch_id", "status", "started_at");
CREATE INDEX "idx_hms_count_rev" ON "hms_stock_counts" ("branch_id", "rev");
CREATE UNIQUE INDEX "uq_hms_count_no" ON "hms_stock_counts" ("branch_id", "count_no");
CREATE INDEX "idx_hms_location_active" ON "hms_stock_locations" ("branch_id", "is_active");
CREATE INDEX "idx_hms_location_rev" ON "hms_stock_locations" ("branch_id", "rev");
CREATE UNIQUE INDEX "uq_hms_location_code" ON "hms_stock_locations" ("branch_id", "code");
CREATE INDEX "idx_hms_stock_medicine" ON "hms_stock_movements" ("medicine_id", "is_voided");
CREATE INDEX "idx_hms_stock_rev" ON "hms_stock_movements" ("branch_id", "rev");
CREATE INDEX "idx_hms_stock_type" ON "hms_stock_movements" ("movement_type");
CREATE INDEX "idx_hms_stock_when" ON "hms_stock_movements" ("branch_id", "moved_at");
CREATE INDEX "idx_hms_transferitem_line" ON "hms_stock_transfer_items" ("stock_transfer_id", "line_no");
CREATE INDEX "idx_hms_transferitem_medicine" ON "hms_stock_transfer_items" ("medicine_id");
CREATE INDEX "idx_hms_transferitem_rev" ON "hms_stock_transfer_items" ("branch_id", "rev");
CREATE INDEX "idx_hms_transferitem_transfer" ON "hms_stock_transfer_items" ("stock_transfer_id");
CREATE INDEX "idx_hms_transfer_from" ON "hms_stock_transfers" ("from_location_id");
CREATE INDEX "idx_hms_transfer_queue" ON "hms_stock_transfers" ("branch_id", "status", "requested_at");
CREATE INDEX "idx_hms_transfer_rev" ON "hms_stock_transfers" ("branch_id", "rev");
CREATE INDEX "idx_hms_transfer_to" ON "hms_stock_transfers" ("to_location_id");
CREATE UNIQUE INDEX "uq_hms_transfer_no" ON "hms_stock_transfers" ("branch_id", "transfer_no");
CREATE UNIQUE INDEX "uq_hms_sync_branch" ON "hms_sync_state" ("branch_id");
CREATE INDEX "idx_hms_tcase_list" ON "hms_theatre_cases" ("branch_id", "scheduled_start");
CREATE INDEX "idx_hms_tcase_patient" ON "hms_theatre_cases" ("patient_id");
CREATE INDEX "idx_hms_tcase_rev" ON "hms_theatre_cases" ("branch_id", "rev");
CREATE INDEX "idx_hms_tcase_room" ON "hms_theatre_cases" ("branch_id", "theatre_id", "scheduled_start");
CREATE INDEX "idx_hms_tcase_status" ON "hms_theatre_cases" ("branch_id", "status");
CREATE INDEX "idx_hms_tcase_visit" ON "hms_theatre_cases" ("visit_id");
CREATE INDEX "idx_hms_tcheck_case_phase" ON "hms_theatre_checklists" ("case_id", "phase");
CREATE INDEX "idx_hms_tcheck_rev" ON "hms_theatre_checklists" ("branch_id", "rev");
CREATE INDEX "idx_hms_tconsent_case" ON "hms_theatre_consents" ("case_id");
CREATE INDEX "idx_hms_tconsent_rev" ON "hms_theatre_consents" ("branch_id", "rev");
CREATE INDEX "idx_hms_tcount_case" ON "hms_theatre_counts" ("case_id");
CREATE INDEX "idx_hms_tcount_open" ON "hms_theatre_counts" ("branch_id", "reconciled");
CREATE INDEX "idx_hms_tcount_rev" ON "hms_theatre_counts" ("branch_id", "rev");
CREATE INDEX "idx_hms_theatre_active" ON "hms_theatres" ("branch_id", "is_active");
CREATE INDEX "idx_hms_theatre_rev" ON "hms_theatres" ("branch_id", "rev");
CREATE UNIQUE INDEX "uq_hms_theatre_code" ON "hms_theatres" ("branch_id", "code");
CREATE INDEX "idx_hms_bb_rx_rev" ON "hms_transfusion_reactions" ("branch_id", "rev");
CREATE INDEX "idx_hms_bb_rx_transfusion" ON "hms_transfusion_reactions" ("transfusion_id");
CREATE INDEX "idx_hms_bb_tx_patient" ON "hms_transfusions" ("patient_id");
CREATE INDEX "idx_hms_bb_tx_queue" ON "hms_transfusions" ("branch_id", "status");
CREATE INDEX "idx_hms_bb_tx_request" ON "hms_transfusions" ("request_id");
CREATE INDEX "idx_hms_bb_tx_rev" ON "hms_transfusions" ("branch_id", "rev");
CREATE INDEX "idx_hms_bb_tx_unit" ON "hms_transfusions" ("unit_id");
CREATE INDEX "idx_hms_user_role_rev" ON "hms_user_roles" ("branch_id", "rev");
CREATE UNIQUE INDEX "uq_hms_user_role" ON "hms_user_roles" ("user_id", "role");
CREATE INDEX "idx_hms_user_branch" ON "hms_users" ("branch_id", "is_active");
CREATE INDEX "idx_hms_user_rev" ON "hms_users" ("branch_id", "rev");
CREATE UNIQUE INDEX "uq_hms_user_email" ON "hms_users" ("email");
CREATE UNIQUE INDEX "uq_hms_user_username" ON "hms_users" ("username");
CREATE INDEX "idx_hms_vbillitem_account" ON "hms_vendor_bill_items" ("account_id");
CREATE INDEX "idx_hms_vbillitem_bill" ON "hms_vendor_bill_items" ("vendor_bill_id");
CREATE INDEX "idx_hms_vbillitem_line" ON "hms_vendor_bill_items" ("vendor_bill_id", "line_no");
CREATE INDEX "idx_hms_vbillitem_rev" ON "hms_vendor_bill_items" ("branch_id", "rev");
CREATE INDEX "idx_hms_vbill_due" ON "hms_vendor_bills" ("branch_id", "status", "due_on");
CREATE INDEX "idx_hms_vbill_rev" ON "hms_vendor_bills" ("branch_id", "rev");
CREATE INDEX "idx_hms_vbill_vendor" ON "hms_vendor_bills" ("vendor_id");
CREATE UNIQUE INDEX "uq_hms_vendor_bill_no" ON "hms_vendor_bills" ("branch_id", "bill_no");
CREATE INDEX "idx_hms_vendor_active" ON "hms_vendors" ("branch_id", "is_active");
CREATE INDEX "idx_hms_vendor_rev" ON "hms_vendors" ("branch_id", "rev");
CREATE UNIQUE INDEX "uq_hms_vendor_code" ON "hms_vendors" ("branch_id", "code");
CREATE INDEX "idx_hms_vlog_rev" ON "hms_visit_status_log" ("branch_id", "rev");
CREATE INDEX "idx_hms_vlog_visit" ON "hms_visit_status_log" ("visit_id", "changed_at");
CREATE INDEX "idx_hms_visit_doctor" ON "hms_visits" ("doctor_id");
CREATE INDEX "idx_hms_visit_patient" ON "hms_visits" ("patient_id", "created_at");
CREATE INDEX "idx_hms_visit_queue" ON "hms_visits" ("branch_id", "status", "created_at");
CREATE INDEX "idx_hms_visit_rev" ON "hms_visits" ("branch_id", "rev");
CREATE UNIQUE INDEX "uq_hms_visit_no" ON "hms_visits" ("branch_id", "visit_no");
CREATE INDEX "idx_hms_vitals_rev" ON "hms_vitals" ("branch_id", "rev");
CREATE INDEX "idx_hms_vitals_visit" ON "hms_vitals" ("visit_id", "recorded_at");
CREATE INDEX "idx_hms_ward_active" ON "hms_wards" ("branch_id", "is_active");
CREATE INDEX "idx_hms_ward_rev" ON "hms_wards" ("branch_id", "rev");
CREATE UNIQUE INDEX "uq_hms_ward_code" ON "hms_wards" ("branch_id", "code");
