# shellcheck shell=bash
# Two movies for return-test.sh. Each has one file, and the first movie also
# gets a second copy that is kept.

owner_parameter=movieId
rescan_command='{"name": "RescanMovie", "movieId": 1}'

# Commands that create the files. The size of each file is in the rows below.
item_files='
for movie in "First Movie (2001)" "Second Movie (2002)"; do
    mkdir -p "/library/items/$movie"
    head -c 1000 /dev/urandom > "/library/items/$movie/$movie Bluray-1080p.mkv"
done'
second_copy_file='head -c 2000 /dev/urandom > "/library/items/First Movie (2001)/First Movie (2001) Bluray-2160p.mkv"'

item_rows=$(
    for id in 1 2; do
        title=$([ "$id" = 1 ] && echo "First Movie" || echo "Second Movie")
        folder="$title (200$id)"
        cat <<SQL
INSERT INTO MovieMetadata (Id, TmdbId, Images, Genres, Title, SortTitle, CleanTitle, OriginalTitle, CleanOriginalTitle, OriginalLanguage, Status, LastInfoSync, Runtime, Year, Ratings, Recommendations, Keywords)
VALUES ($id, 99999990$id, '[]', '[]', '$title', lower('$title'), lower(replace('$title', ' ', '')), '$title', lower(replace('$title', ' ', '')), 1, 3, '2026-01-01 00:00:00Z', 90, 200$id, '{}', '[]', '[]');
INSERT INTO Movies (Id, Path, Monitored, QualityProfileId, Added, Tags, MovieFileId, MinimumAvailability, MovieMetadataId)
VALUES ($id, '/library/items/$folder', 1, 1, '2026-01-01 00:00:00Z', '[1]', $id, 3, $id);
INSERT INTO MovieFiles (Id, MovieId, Quality, Size, DateAdded, RelativePath, Languages, IndexerFlags)
VALUES ($id, $id, '{"quality": 7, "revision": {"version": 1, "real": 0, "isRepack": false}}', 1000, '2026-01-01 00:00:00Z', '$folder Bluray-1080p.mkv', '[1]', 0);
SQL
    done
)

second_copy_rows=$(cat <<'SQL'
INSERT INTO MultifileFiles (OwnerId, RelativePath, Size, Replaceable, Quality, Languages, IndexerFlags, DateAdded)
VALUES (1, 'First Movie (2001) Bluray-2160p.mkv', 2000, 0, '{"quality": 19, "revision": {"version": 1, "real": 0, "isRepack": false}}', '[1]', 0, '2026-01-01 00:00:00Z');
SQL
)
versions_with_second_copy='extra kept First Movie (2001) Bluray-2160p.mkv
main kept First Movie (2001) Bluray-1080p.mkv'

# In the last part of the test, we delete this main file.
replaced_main_file='First Movie (2001) Bluray-1080p.mkv'
versions_after_promotion='main kept First Movie (2001) Bluray-2160p.mkv'

expect_items() {
    local items
    items=$(api GET movie | jq -r '.[] | "\(.title) \(.hasFile) \(.movieFile.relativePath) \(.movieFile.size)"' | sort)
    [ "$items" = "First Movie true First Movie (2001) Bluray-1080p.mkv 1000
Second Movie true Second Movie (2002) Bluray-1080p.mkv 1000" ] || fail "The movies are not complete:" "$items"
}

expect_promoted_file() {
    local file
    file=$(api GET movie/1 | jq -r .movieFile.relativePath)
    [ "$file" = "First Movie (2001) Bluray-2160p.mkv" ] || fail "The main file of the first movie is \"$file\"."
}
