-- Rights of an import tool: it delivers into the intake and cannot touch the published weather.
-- Run once as the owner of the database, for a login role that exists already:
--   psql -v importer=wkp_importer -f importer-role.sql
grant usage on schema intake to :"importer";
grant select, insert, update on intake.delivery to :"importer";
grant select, insert on intake.point, intake.typical, intake.forecast to :"importer";
grant select on intake.seen to :"importer";
