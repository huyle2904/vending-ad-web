-- VendAD showcase data for a disposable PostgreSQL database.
--
-- Replaces every device, video, playlist and schedule owned by the demo user with a believable
-- fleet: 16 vending screens around Ho Chi Minh City, 15 uploaded ad videos, 2 YouTube links,
-- 5 playlists and 10 schedules (playing now, upcoming, ended and paused).
-- It also adds four extra portal accounts so the admin pages have something to manage.
--
-- Never run this against a shared or production database.
--
-- Usage (run scripts/demo/build-demo-media.ps1 first so the video files exist):
--   psql "<connection>" -v ON_ERROR_STOP=1 -v demo_username=test@test -f scripts/demo/seed-showcase-postgres.sql
--
-- Devices count as online while "LastSeen" is younger than DevicePresence:OnlineTtlSeconds (90 s).
-- Without real players, keep the online part of the fleet fresh with:
--   UPDATE "Devices" SET "LastSeen" = NOW() WHERE "DeviceCode" = ANY (string_to_array('<codes>', ','));
-- The script prints the codes to keep online at the end.

\set ON_ERROR_STOP on
\encoding UTF8

BEGIN;

CREATE TEMP TABLE showcase_user ON COMMIT DROP AS
SELECT "Id" AS id FROM "Users" WHERE "Username" = :'demo_username';

DO $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM showcase_user) THEN
        RAISE EXCEPTION 'Demo user not found. Create it first (sign up or scripts/seed-fake-data-postgres.sql).';
    END IF;
END $$;

-- Wipe the demo user's content. Schedules cascade to their devices and items; videos cascade to playlist items.
DELETE FROM "PlaybackSchedules" WHERE "UserId" IN (SELECT id FROM showcase_user);
DELETE FROM "Playlists" WHERE "UserId" IN (SELECT id FROM showcase_user);
DELETE FROM "Medias" WHERE "UserId" IN (SELECT id FROM showcase_user);
DELETE FROM "PlaybackScheduleDevices" WHERE "DeviceId" IN (SELECT "Id" FROM "Devices" WHERE "UserId" IN (SELECT id FROM showcase_user));
DELETE FROM "Devices" WHERE "UserId" IN (SELECT id FROM showcase_user);

-- Local wall-clock helpers (the portal stores dates as UTC and times of day as Vietnam local time).
CREATE TEMP TABLE showcase_clock ON COMMIT DROP AS
SELECT (NOW() AT TIME ZONE 'Asia/Ho_Chi_Minh')::date AS today;

-- Fleet -------------------------------------------------------------------------------------------
CREATE TEMP TABLE showcase_devices (
    code text, name text, location text, online boolean, offline_for interval,
    mode text, local_file text, current_file text, claimed_days int
) ON COMMIT DROP;

INSERT INTO showcase_devices VALUES
    ('VM-AIR-01', 'Gate 12 cooler',        'Tan Son Nhat T3 · Gate 12',           TRUE,  NULL,                  'Online', NULL, 'cold-brew-launch-15s.mp4',     190),
    ('VM-AIR-02', 'Arrivals cooler',       'Tan Son Nhat T3 · Arrivals hall',     TRUE,  NULL,                  'Online', NULL, 'summer-sale-10s.mp4',          190),
    ('VM-MET-01', 'Ben Thanh concourse',   'Metro Line 1 · Ben Thanh concourse',  TRUE,  NULL,                  'Online', NULL, 'fresh-orange-juice-15s.mp4',   160),
    ('VM-MET-02', 'Thao Dien exit B',      'Metro Line 1 · Thao Dien exit B',     TRUE,  NULL,                  'Online', NULL, 'pay-by-qr-8s.mp4',             160),
    ('VM-MET-03', 'Suoi Tien depot',       'Metro Line 1 · Suoi Tien depot',      FALSE, INTERVAL '3 hours 12 minutes', 'Online', NULL, NULL,                  158),
    ('VM-MAL-01', 'Atrium snack wall',     'Riverside Mall · Level 1 atrium',     TRUE,  NULL,                  'Online', NULL, 'healthy-picks-20s.mp4',        120),
    ('VM-MAL-02', 'Cinema lobby',          'Riverside Mall · Cinema lobby',       TRUE,  NULL,                  'Local',  'latte-your-way-15s.mp4', 'latte-your-way-15s.mp4', 120),
    ('VM-OFF-01', 'Food court',            'Lotus Tower · B1 food court',         TRUE,  NULL,                  'Online', NULL, 'berry-yogurt-cup-10s.mp4',      95),
    ('VM-OFF-02', '21st floor pantry',     'Lotus Tower · 21st floor pantry',     TRUE,  NULL,                  'Online', NULL, 'honey-oat-bar-10s.mp4',         95),
    ('VM-UNI-01', 'Library lobby',         'Saigon Tech campus · Library lobby',  TRUE,  NULL,                  'Online', NULL, 'veggie-crisps-15s.mp4',         70),
    ('VM-HOS-01', 'East wing lobby',       'City Hospital · East wing lobby',     FALSE, INTERVAL '2 days 5 hours',  'Online', NULL, NULL,                      64),
    ('VM-GYM-01', 'Peak Fitness D7',       'Peak Fitness · District 7',           TRUE,  NULL,                  'Online', NULL, 'strawberry-smoothie-15s.mp4',   41),
    ('VM-GYM-02', 'Peak Fitness Thu Duc',  'Peak Fitness · Thu Duc',              FALSE, INTERVAL '47 minutes',     'Online', NULL, NULL,                        41),
    ('VM-STA-01', 'Hall B',                'Saigon Station · Hall B',             TRUE,  NULL,                  'Online', NULL, 'summer-sale-10s.mp4',           30),
    ('VM-PRK-01', 'North gate kiosk',      'Tao Dan Park · North gate',           FALSE, INTERVAL '19 hours',       'Online', NULL, NULL,                        22),
    ('VM-HTL-01', 'Lobby bar',             'Harbour Hotel · Lobby',               TRUE,  NULL,                  'Online', NULL, 'coffee-break-15s.mp4',          12);

INSERT INTO "Devices" (
    "DeviceCode", "DeviceName", "Location", "ClaimCode", "ClaimedAt",
    "DeviceSecretHash", "DeviceSecretCreatedAt", "DeviceSecretRevokedAt",
    "LastSeen", "IsActive", "UserId", "PlaybackMode", "LocalFileName", "LocalFileStartedUtc", "CurrentFileName"
)
SELECT
    d.code, d.name, d.location, NULL, NOW() - make_interval(days => d.claimed_days),
    -- A well-formed hash of a throwaway secret: the admin page shows an active secret, no real player can use it.
    'AQAAAAIAAYagAAAAEDplMXplhQEWvSrv/Cq0ac83gz228/to+YagKhak0DMZTC7STAxXblx8LROyQoO1eQ==', NOW() - make_interval(days => d.claimed_days), NULL,
    CASE WHEN d.online THEN NOW() ELSE NOW() - d.offline_for END,
    TRUE, u.id, d.mode, d.local_file,
    CASE WHEN d.local_file IS NULL THEN NULL ELSE NOW() - INTERVAL '38 minutes' END,
    d.current_file
FROM showcase_devices d CROSS JOIN showcase_user u
ON CONFLICT ("DeviceCode") DO UPDATE SET
    "DeviceName" = EXCLUDED."DeviceName",
    "Location" = EXCLUDED."Location",
    "LastSeen" = EXCLUDED."LastSeen",
    "DeviceSecretHash" = EXCLUDED."DeviceSecretHash",
    "UserId" = EXCLUDED."UserId",
    "PlaybackMode" = EXCLUDED."PlaybackMode",
    "LocalFileName" = EXCLUDED."LocalFileName",
    "LocalFileStartedUtc" = EXCLUDED."LocalFileStartedUtc",
    "CurrentFileName" = EXCLUDED."CurrentFileName",
    "IsActive" = TRUE;

-- Video library ------------------------------------------------------------------------------------
CREATE TEMP TABLE showcase_media (slug text, seconds int, bytes bigint, uploaded_days_ago int) ON COMMIT DROP;
INSERT INTO showcase_media VALUES
    ('cold-brew-launch',          15,  733691,  3),
    ('summer-sale',               10,  393652, 10),
    ('pay-by-qr',                  8,  539540, 34),
    ('fresh-orange-juice',        15, 1084044, 12),
    ('healthy-picks',             20, 1169916, 15),
    ('berry-yogurt-cup',          10,  417188, 15),
    ('strawberry-smoothie',       15, 1549377, 16),
    ('honey-oat-bar',             10,  471305, 21),
    ('veggie-crisps',             15, 1267144,  6),
    ('morning-espresso-2for1',    10,  521801, 28),
    ('oat-flat-white',            15,  702718, 26),
    ('slow-coffee-fast-machine',  20,  902324, 40),
    ('latte-your-way',            15,  731446,  8),
    ('coffee-break',              15,  570744, 19),
    ('house-roast-of-the-week',   20, 1204323,  1);

INSERT INTO "Medias" ("FileName", "FileUrl", "FileSize", "ThumbnailUrl", "DurationSeconds", "MediaType", "UploadedAt", "UserId")
SELECT
    format('%s-%ss.mp4', m.slug, m.seconds),
    format('/uploads/demo/%s.mp4', m.slug),
    m.bytes,
    format('/uploads/demo/%s.jpg', m.slug),
    m.seconds,
    0,
    NOW() - make_interval(days => m.uploaded_days_ago, hours => (m.seconds % 7)),
    u.id
FROM showcase_media m CROSS JOIN showcase_user u;

INSERT INTO "Medias" ("FileName", "FileUrl", "FileSize", "ThumbnailUrl", "DurationSeconds", "MediaType", "UploadedAt", "UserId")
SELECT v.name, v.url, 0, v.thumb, NULL, 1, NOW() - make_interval(days => v.days), u.id
FROM (VALUES
    ('YouTube - aqz-KE-bpKQ', 'https://www.youtube.com/watch?v=aqz-KE-bpKQ', 'https://img.youtube.com/vi/aqz-KE-bpKQ/hqdefault.jpg', 9),
    ('YouTube - R6MlUcmOul8', 'https://www.youtube.com/watch?v=R6MlUcmOul8', 'https://img.youtube.com/vi/R6MlUcmOul8/hqdefault.jpg', 24)
) AS v(name, url, thumb, days)
CROSS JOIN showcase_user u;

CREATE TEMP TABLE showcase_media_ids ON COMMIT DROP AS
SELECT m."Id" AS id, split_part(m."FileUrl", '/', 4) AS file
FROM "Medias" m WHERE m."UserId" IN (SELECT id FROM showcase_user) AND m."MediaType" = 0;

-- Playlists ----------------------------------------------------------------------------------------
CREATE TEMP TABLE showcase_playlists (name text, created_days_ago int, files text[]) ON COMMIT DROP;
INSERT INTO showcase_playlists VALUES
    ('Morning coffee run',   30, ARRAY['morning-espresso-2for1.mp4', 'oat-flat-white.mp4', 'cold-brew-launch.mp4', 'slow-coffee-fast-machine.mp4']),
    ('Healthy afternoon',    18, ARRAY['healthy-picks.mp4', 'berry-yogurt-cup.mp4', 'strawberry-smoothie.mp4', 'fresh-orange-juice.mp4', 'honey-oat-bar.mp4']),
    ('Summer promo',         11, ARRAY['summer-sale.mp4', 'cold-brew-launch.mp4', 'fresh-orange-juice.mp4', 'pay-by-qr.mp4']),
    ('Gym and campus',        7, ARRAY['veggie-crisps.mp4', 'honey-oat-bar.mp4', 'strawberry-smoothie.mp4', 'pay-by-qr.mp4']),
    ('Evening wind-down',     5, ARRAY['latte-your-way.mp4', 'coffee-break.mp4', 'house-roast-of-the-week.mp4']);

INSERT INTO "Playlists" ("Name", "UserId", "IsActive", "CreatedAt")
SELECT p.name, u.id, TRUE, NOW() - make_interval(days => p.created_days_ago)
FROM showcase_playlists p CROSS JOIN showcase_user u;

INSERT INTO "PlaylistItems" ("PlaylistId", "MediaId", "OrderIndex")
SELECT pl."Id", mi.id, f.ord - 1
FROM showcase_playlists p
JOIN "Playlists" pl ON pl."Name" = p.name AND pl."UserId" IN (SELECT id FROM showcase_user)
CROSS JOIN LATERAL unnest(p.files) WITH ORDINALITY AS f(file, ord)
JOIN showcase_media_ids mi ON mi.file = f.file;

-- Schedules ----------------------------------------------------------------------------------------
-- start_offset / end_offset are days relative to today (local), times are local wall-clock times.
CREATE TEMP TABLE showcase_schedules (
    name text, start_offset int, end_offset int, start_time interval, end_time interval,
    active boolean, created_days_ago int, devices text[], files text[]
) ON COMMIT DROP;
INSERT INTO showcase_schedules VALUES
    ('Summer cold drinks promo',      -10, 20, '06:00', '23:00', TRUE,  11,
        ARRAY['VM-AIR-02', 'VM-MET-01', 'VM-MET-02', 'VM-MET-03', 'VM-STA-01'],
        ARRAY['summer-sale.mp4', 'cold-brew-launch.mp4', 'fresh-orange-juice.mp4', 'pay-by-qr.mp4']),
    ('Cold brew launch · Airport',     -3, 35, '05:00', '23:30', TRUE,   3,
        ARRAY['VM-AIR-01', 'VM-AIR-02'],
        ARRAY['cold-brew-launch.mp4', 'oat-flat-white.mp4', 'pay-by-qr.mp4']),
    ('Office lunch and afternoon',    -14, 16, '10:30', '23:00', TRUE,  15,
        ARRAY['VM-OFF-01', 'VM-OFF-02', 'VM-MAL-01'],
        ARRAY['healthy-picks.mp4', 'berry-yogurt-cup.mp4', 'honey-oat-bar.mp4', 'fresh-orange-juice.mp4']),
    ('Campus and gym healthy picks',   -6, 24, '06:00', '23:00', TRUE,   7,
        ARRAY['VM-UNI-01', 'VM-GYM-01', 'VM-GYM-02', 'VM-HOS-01'],
        ARRAY['veggie-crisps.mp4', 'strawberry-smoothie.mp4', 'honey-oat-bar.mp4', 'pay-by-qr.mp4']),
    ('Evening wind-down',              -4, 26, '06:00', '23:30', TRUE,   5,
        ARRAY['VM-HTL-01', 'VM-PRK-01', 'VM-MAL-02'],
        ARRAY['latte-your-way.mp4', 'coffee-break.mp4', 'house-roast-of-the-week.mp4']),
    ('Morning coffee run',              1, 30, '06:00', '10:00', TRUE,   2,
        ARRAY['VM-AIR-01', 'VM-MET-01', 'VM-MET-02', 'VM-OFF-01', 'VM-OFF-02', 'VM-STA-01', 'VM-UNI-01'],
        ARRAY['morning-espresso-2for1.mp4', 'oat-flat-white.mp4', 'slow-coffee-fast-machine.mp4']),
    ('Weekend brunch specials',         2, 3, '08:00', '14:00', TRUE,    1,
        ARRAY['VM-MAL-01', 'VM-MAL-02', 'VM-HTL-01', 'VM-PRK-01'],
        ARRAY['berry-yogurt-cup.mp4', 'strawberry-smoothie.mp4', 'latte-your-way.mp4']),
    ('Lunar New Year countdown',       30, 66, '07:00', '22:00', TRUE,   1,
        ARRAY['VM-AIR-01', 'VM-AIR-02', 'VM-MET-01', 'VM-STA-01', 'VM-MAL-01'],
        ARRAY['summer-sale.mp4', 'pay-by-qr.mp4', 'house-roast-of-the-week.mp4']),
    ('Mid-autumn mooncake week',      -90, -83, '07:00', '21:00', TRUE,  95,
        ARRAY['VM-MAL-01', 'VM-OFF-01'],
        ARRAY['coffee-break.mp4', 'house-roast-of-the-week.mp4']),
    ('Hospital lobby calm loop',      -20, 40, '07:00', '20:00', FALSE, 21,
        ARRAY['VM-HOS-01'],
        ARRAY['slow-coffee-fast-machine.mp4', 'coffee-break.mp4']);

INSERT INTO "PlaybackSchedules" ("Name", "UserId", "StartDate", "EndDate", "StartTime", "EndTime", "IsActive", "IsImmediate", "ImmediateStartedAt", "CreatedAt")
SELECT
    s.name, u.id,
    ((c.today + s.start_offset)::timestamp AT TIME ZONE 'Asia/Ho_Chi_Minh'),
    ((c.today + s.end_offset + 1)::timestamp - INTERVAL '1 microsecond') AT TIME ZONE 'Asia/Ho_Chi_Minh',
    s.start_time, s.end_time, s.active, FALSE, NULL,
    NOW() - make_interval(days => s.created_days_ago)
FROM showcase_schedules s CROSS JOIN showcase_user u CROSS JOIN showcase_clock c;

INSERT INTO "PlaybackScheduleDevices" ("PlaybackScheduleId", "DeviceId")
SELECT ps."Id", d."Id"
FROM showcase_schedules s
JOIN "PlaybackSchedules" ps ON ps."Name" = s.name AND ps."UserId" IN (SELECT id FROM showcase_user)
CROSS JOIN LATERAL unnest(s.devices) AS code
JOIN "Devices" d ON d."DeviceCode" = code;

INSERT INTO "PlaybackScheduleItems" ("PlaybackScheduleId", "MediaId", "OrderIndex")
SELECT ps."Id", mi.id, f.ord - 1
FROM showcase_schedules s
JOIN "PlaybackSchedules" ps ON ps."Name" = s.name AND ps."UserId" IN (SELECT id FROM showcase_user)
CROSS JOIN LATERAL unnest(s.files) WITH ORDINALITY AS f(file, ord)
JOIN showcase_media_ids mi ON mi.file = f.file;

-- Extra portal accounts for the admin pages (no usable password: the hash is a placeholder) ---------
INSERT INTO "Users" ("Username", "Email", "PasswordHash", "FullName", "CreatedAt", "IsActive")
VALUES
    ('marketing@northline.example', 'marketing@northline.example', 'showcase-no-login', 'Northline Marketing', NOW() - INTERVAL '120 days', TRUE),
    ('linh.tran@freshbox.example',  'linh.tran@freshbox.example',  'showcase-no-login', 'Linh Tran',           NOW() - INTERVAL '64 days',  TRUE),
    ('minh.le@kioskhub.example',    'minh.le@kioskhub.example',    'showcase-no-login', 'Minh Le',             NOW() - INTERVAL '31 days',  TRUE),
    ('ops@cornerstore.example',     'ops@cornerstore.example',     'showcase-no-login', 'Corner Store Ops',    NOW() - INTERVAL '210 days', FALSE)
ON CONFLICT ("Username") DO NOTHING;

COMMIT;

SELECT string_agg("DeviceCode", ',' ORDER BY "DeviceCode") AS keep_online
FROM "Devices"
WHERE "UserId" = (SELECT "Id" FROM "Users" WHERE "Username" = :'demo_username')
  AND "LastSeen" > NOW() - INTERVAL '1 minute';
