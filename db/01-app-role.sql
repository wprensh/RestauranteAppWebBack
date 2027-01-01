-- Rol con el que trabaja la API: no es dueño de las tablas ni puede saltarse RLS.
-- Solo para desarrollo y pruebas; en Neon se crea aparte, con una contraseña propia.
CREATE ROLE restaurante_app LOGIN PASSWORD 'solo-desarrollo' NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE;
GRANT USAGE ON SCHEMA public TO restaurante_app;
ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO restaurante_app;
