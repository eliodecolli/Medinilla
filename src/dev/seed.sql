-- =============================================================================
-- Medinilla development auto-registration account seed.
--
-- WARNING: This script deletes all rows from the public core_* application
-- tables before reseeding the account. The EF Core migration history is
-- intentionally left intact.
--
-- The account is only for development auto-registration, when
-- Provisioning:AutoRegisterAccountName is set in development settings. Normal
-- chargers are provisioned through the gRPC ProvisioningService.
-- =============================================================================

BEGIN;

-- Delete child/configuration data before the entities it references.
DELETE FROM public.core_command_executions;
DELETE FROM public.core_component_variables;
DELETE FROM public.core_charger_components;
DELETE FROM public.core_report_base_statuses;
DELETE FROM public.core_ocpp201_transaction_samples;
DELETE FROM public.core_ocpp201_transaction_snapshots;
DELETE FROM public.core_ocpp201_transaction_events;
DELETE FROM public.core_ocpp16_transaction_samples;
DELETE FROM public.core_ocpp16_transactions;
DELETE FROM public.core_id_token;
DELETE FROM public.core_auth_user;
DELETE FROM public.core_auth_details;
DELETE FROM public.core_tariff;
DELETE FROM public.core_evse_connector;
DELETE FROM public.core_charger_credential;
DELETE FROM public.core_charging_station;
DELETE FROM public.core_account;

-- Development auto-registration looks up this account when an unknown charging station boots.
INSERT INTO public.core_account ("Id", "Name")
VALUES (gen_random_uuid(), 'MedinillaTest-Core');

COMMIT;

SELECT "Id", "Name"
FROM public.core_account
WHERE "Name" = 'MedinillaTest-Core';
