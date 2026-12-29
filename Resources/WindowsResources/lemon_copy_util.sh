#!/system/bin/sh
# Moves files by copying (new files owned by shell, mode 644) and deleting the source.
# Usage: lemon_copy_util.sh <source_directory> <destination_directory> [keep]
# keep: never overwrite a file that already exists in the destination; the source copy is left in place.
# Prints one line per file (LEMON_MOVED <bytes> <path>, LEMON_SKIPPED <path>, LEMON_FAILED <path>) or LEMON_NOSOURCE.

if [ "$#" -lt 2 ]; then
    echo "Usage: $0 <source_directory> <destination_directory> [keep]"
    exit 1
fi

SOURCE_DIR="$1"
DEST_DIR="$2"
KEEP="$3"

if [ ! -d "$SOURCE_DIR" ]; then
    echo "LEMON_NOSOURCE"
    exit 0
fi

mkdir -p "$DEST_DIR"

find "$SOURCE_DIR" -type f | while IFS= read -r filepath; do
    rel="${filepath#$SOURCE_DIR/}"
    dest_path="$DEST_DIR/$rel"
    if [ "$KEEP" = "keep" ] && [ -e "$dest_path" ]; then
        echo "LEMON_SKIPPED $rel"
        continue
    fi
    mkdir -p "$(dirname "$dest_path")"
    size=$(stat -c %s "$filepath" 2>/dev/null || echo 0)
    # only delete the source once the copy itself succeeded
    if dd if="$filepath" of="$dest_path" bs=4M 2>/dev/null; then
        chmod 644 "$dest_path"
        rm "$filepath"
        echo "LEMON_MOVED $size $rel"
    else
        rm -f "$dest_path"
        echo "LEMON_FAILED $rel"
    fi
done

find "$SOURCE_DIR" -type d -empty -delete
