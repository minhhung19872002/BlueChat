-- Runs once when the PostgreSQL volume is created. The role and database come from POSTGRES_USER / POSTGRES_DB of
-- the official image; here only the extensions BlueChat needs (multilingual search, spec §1 and §0.2).
\connect bluechat
CREATE EXTENSION IF NOT EXISTS unaccent;
CREATE EXTENSION IF NOT EXISTS pg_trgm;
