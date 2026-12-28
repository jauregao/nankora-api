#!/bin/bash
# Roda uma única vez, quando o volume do PostgreSQL está vazio.
# Um banco por serviço. A aplicação não é dona das tabelas, para o Row-Level Security valer.
set -eo pipefail

psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname "$POSTGRES_DB" \
  -v booking_owner_pw="$BOOKING_OWNER_PASSWORD" \
  -v booking_app_pw="$BOOKING_APP_PASSWORD" \
  -v notification_pw="$NOTIFICATION_DB_PASSWORD" \
  -v assistant_pw="$ASSISTANT_DB_PASSWORD" <<'SQL'
CREATE ROLE booking_owner LOGIN PASSWORD :'booking_owner_pw';
CREATE ROLE booking_app LOGIN PASSWORD :'booking_app_pw';
CREATE ROLE notification_app LOGIN PASSWORD :'notification_pw';

CREATE ROLE assistant_app LOGIN PASSWORD :'assistant_pw';

CREATE DATABASE nankora_assistant OWNER assistant_app;
CREATE DATABASE nankora_booking OWNER booking_owner;
CREATE DATABASE nankora_notification OWNER notification_app;
REVOKE CONNECT ON DATABASE nankora_booking, nankora_notification, nankora_assistant FROM PUBLIC;
GRANT CONNECT ON DATABASE nankora_booking TO booking_app;

\connect nankora_assistant
-- Só o superusuário cria a extensão; as tabelas de conhecimento chegam na IA-2.
CREATE EXTENSION vector;

\connect nankora_booking
-- Tabelas do outbox do Wolverine, fora do schema de negócio.
CREATE SCHEMA wolverine AUTHORIZATION booking_app;
GRANT USAGE ON SCHEMA public TO booking_app;
SQL
