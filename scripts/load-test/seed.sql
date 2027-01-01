-- The rows of the load test (#716). run.sh pipes this file into psql, in the migrated and still empty
-- translation database, with three variables: rows, approved, waiting.
--
-- All text is made up, because the texts of the game must not enter this public repo. Two things in it
-- matter, and run.sh and crowd.js check both:
--   the English needs many different words and some rare letters, or every text looks like every other one,
--   and the editor's search for the same English becomes many times slower than on production, where half of
--   the editor pages open in under 90 ms (December 2026)
--   the Polish repeats itself more, because the real file compresses to about a quarter
--
-- The id of each row comes from its number, so crowd.js can work out the addresses:
--   1 .. approved                        approved rows, the content of the file
--   approved + 1 .. approved + waiting   rows with a text that waits for an approval
--   the rest                             untranslated rows

\set ON_ERROR_STOP on
SET search_path = translation, public;
-- Rows and proposals point at each other. This turns the foreign keys off for the load, and the last
-- statement checks the pointers instead.
SET session_replication_role = replica;
SET synchronous_commit = off;
SET max_parallel_workers_per_gather = 0;
SET work_mem = '256MB';

CREATE FUNCTION pg_temp.made_up_words(starts text[], middles text[], ends text[], how_many int)
RETURNS text[] LANGUAGE plpgsql AS $$
DECLARE
    words text[] := '{}';
    word text;
BEGIN
    FOR number IN 1..how_many LOOP
        -- The frequent words come first, and they are short, as in a real language.
        -- The sounds at the start of each list come up more often, so some letters are rare.
        word := '';
        FOR syllable IN 1..(1 + floor(random() * least(3, 1 + number / 200.0)))::int LOOP
            word := word
                || starts[1 + floor(power(random(), 2) * array_length(starts, 1))::int]
                || middles[1 + floor(power(random(), 2) * array_length(middles, 1))::int]
                || ends[1 + floor(power(random(), 2) * array_length(ends, 1))::int];
        END LOOP;
        words := words || word;
    END LOOP;
    RETURN words;
END $$;

CREATE FUNCTION pg_temp.made_up_texts(words text[], how_many int, mean_words float, skew float)
RETURNS TABLE (number int, body text) LANGUAGE plpgsql AS $$
DECLARE
    word_count int := array_length(words, 1);
BEGIN
    FOR row_number IN 1..how_many LOOP
        number := row_number;
        body := '';
        -- Most texts are short and a few are long. 1.54 is the average of the power.
        FOR position IN 1..(1 + floor(power(-ln(1 - random()), 1.7) * mean_words / 1.54))::int LOOP
            body := body || ' ' || words[1 + floor(power(random(), skew) * word_count)::int];
        END LOOP;
        body := ltrim(body) || '.';
        RETURN NEXT;
    END LOOP;
END $$;

SELECT setseed(0.716);

CREATE TEMP TABLE english AS
SELECT number, body FROM pg_temp.made_up_texts(
    pg_temp.made_up_words(
        string_to_array(',b,c,d,f,g,h,j,k,l,m,n,p,r,s,t,v,w,y,br,cl,dr,fr,gr,pl,sh,sl,st,th,tr,wh,q,x,z,sk,sp,sw,sn,sm,tw,bl,fl,gl,cr,pr,ch,kn,wr,gh,kh,dw', ','),
        string_to_array('a,e,i,o,u,a,e,i,o,ea,oo,ou,ai,au,ei,eo,ia,ie,oi,ui,y,ae,ay,ow', ','),
        string_to_array(',,,,n,r,l,s,t,d,m,ck,ll,nd,ng,rt,st,b,f,g,k,p,x,z,sk,lt,mp,rk,rn,rd,ft,pt,ss,tch,mb,lk,gh,ph,sh,th', ','), 20000),
    :rows, 9, 3);
CREATE TEMP TABLE polish AS
SELECT number, body FROM pg_temp.made_up_texts(
    pg_temp.made_up_words(
        string_to_array('na,za,po,wy,nie,prze,ość,ać,ów,ka,mi,ję,ły,rze,szu,cho,dzi,sta,krę,wo,ro,bił,dą,ści,że,go,tu,ma,ki,ra', ','),
        '{""}', '{""}', 3000),
    :approved + :waiting, 11, 5);
ANALYZE english;
ANALYZE polish;

INSERT INTO "GameVersions" ("Id", "LotroNotationVersion", "DetectedAt", "Status")
VALUES ('01990000-0000-7000-9000-000000000001', '50.3', now() - interval '30 days', 'Processed');

INSERT INTO "Translators" ("Id", "IdentityId", "DisplayName", "ProvisionedAt")
VALUES
    ('01990000-0000-7000-a000-000000000001', '01990000-0000-7000-a001-000000000001', 'First translator', now() - interval '30 days'),
    ('01990000-0000-7000-a000-000000000002', '01990000-0000-7000-a001-000000000002', 'Second translator', now() - interval '30 days');

INSERT INTO "Translations" (
    "Id", "FileId", "GossipId", "SourceText", "TranslatedText", "Status", "IntroducedInVersion",
    "SubmittedById", "ApprovedById", "LiveProposalId", "WaitingProposalId", "CreatedAt", "UpdatedAt")
SELECT
    ('01990000-0000-7000-8000-' || lpad(to_hex(english.number), 12, '0'))::uuid,
    -- A text file of the game has the high byte 0x25, and this gives each one eight texts.
    620756992 + english.number / 8,
    100000000 + english.number * 37 % 100000000,
    english.body,
    polish.body,
    CASE
        WHEN english.number <= :approved THEN 'Approved'
        WHEN english.number <= :approved + :waiting THEN 'Draft'
        ELSE 'Untranslated'
    END,
    '01990000-0000-7000-9000-000000000001',
    CASE WHEN polish.number IS NOT NULL THEN '01990000-0000-7000-a000-000000000002'::uuid END,
    CASE WHEN english.number <= :approved THEN '01990000-0000-7000-a000-000000000001'::uuid END,
    CASE WHEN english.number <= :approved THEN ('01990000-0000-7000-b000-' || lpad(to_hex(english.number), 12, '0'))::uuid END,
    CASE WHEN english.number > :approved AND polish.number IS NOT NULL
        THEN ('01990000-0000-7000-b000-' || lpad(to_hex(english.number), 12, '0'))::uuid END,
    now() - interval '20 days',
    now() - interval '10 days'
FROM english
LEFT JOIN polish ON polish.number = english.number
ORDER BY english.number;

INSERT INTO "TranslationProposals" (
    "Id", "TranslationId", "Text", "AuthorId", "Origin", "Outcome", "CreatedAt", "WrittenAt", "DecidedAt", "DecidedById")
SELECT
    ('01990000-0000-7000-b000-' || lpad(to_hex(number), 12, '0'))::uuid,
    ('01990000-0000-7000-8000-' || lpad(to_hex(number), 12, '0'))::uuid,
    body,
    '01990000-0000-7000-a000-000000000002',
    'Save',
    CASE WHEN number <= :approved THEN 'Approved' ELSE 'Waiting' END,
    now() - interval '15 days',
    now() - interval '15 days',
    CASE WHEN number <= :approved THEN now() - interval '10 days' END,
    CASE WHEN number <= :approved THEN '01990000-0000-7000-a000-000000000001'::uuid END
FROM polish
ORDER BY number;

-- As many quests and deeds as the game has. Every approval counts their progress again, so without them
-- the database would have too little to do.
INSERT INTO "CatalogEntries" ("Id", "Did", "Kind", "Name", "Category", "Level")
SELECT
    ('01990000-0000-7000-c000-' || lpad(to_hex(entry), 12, '0'))::uuid,
    1879048192 + entry,
    CASE WHEN entry <= 15500 THEN 'Quest' ELSE 'Deed' END,
    left(english.body, 60),
    'Category ' || entry % 60,
    1 + entry % 150
FROM generate_series(1, 21000) AS entry
JOIN english ON english.number = entry;

INSERT INTO "CatalogTextSlots" ("Id", "EntryId", "Role", "SortOrder", "FileId", "GossipId")
SELECT
    ('01990000-0000-7000-d000-' || lpad(to_hex(slot), 12, '0'))::uuid,
    ('01990000-0000-7000-c000-' || lpad(to_hex(1 + slot % 21000), 12, '0'))::uuid,
    CASE slot / 21000 WHEN 0 THEN 'Name' WHEN 1 THEN 'Description' ELSE 'Objective' END,
    slot / 21000,
    translation."FileId",
    translation."GossipId"
FROM generate_series(0, 217999) AS slot
JOIN "Translations" AS translation
    ON translation."Id" = ('01990000-0000-7000-8000-' || lpad(to_hex(slot + 1), 12, '0'))::uuid;

-- The API builds the file again at its start only when one is stored. This one makes it do so, and the
-- real one replaces it.
INSERT INTO "TranslationArtifacts" ("Id", "Language", "Content", "ContentHash", "GeneratedAt")
VALUES (
    '01990000-0000-7000-e000-000000000001', 'pl', '# placeholder',
    upper(encode(sha256(convert_to('# placeholder', 'UTF8')), 'hex')), now());

DO $$
BEGIN
    IF EXISTS (
        SELECT FROM "Translations" AS translation
        LEFT JOIN "TranslationProposals" AS proposal
            ON proposal."Id" = coalesce(translation."LiveProposalId", translation."WaitingProposalId")
            AND proposal."TranslationId" = translation."Id"
        WHERE translation."TranslatedText" IS NOT NULL AND proposal."Id" IS NULL)
    THEN
        RAISE EXCEPTION 'The seed is broken: a row points at no proposal of its own';
    END IF;
END $$;

VACUUM ANALYZE;
