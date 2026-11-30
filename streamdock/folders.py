from pathlib import Path


EXTENSIONS = {
    "archives": {".zip", ".7z", ".rar", ".tar", ".gz", ".bz2", ".xz", ".zst", ".tgz", ".tbz2"},
    "videos": {".mp4", ".mkv", ".mov", ".avi", ".webm", ".m4v", ".wmv", ".mpeg", ".mpg"},
    "documents": {".pdf", ".doc", ".docx", ".txt", ".rtf", ".odt", ".xls", ".xlsx", ".csv", ".ppt", ".pptx"},
    "installers": {".exe", ".msi", ".msix", ".msixbundle", ".appx", ".appxbundle", ".apk"},
}


def validated_folders(folders):
    if not isinstance(folders, dict) or any(key not in EXTENSIONS for key in folders):
        raise ValueError("Choose folders for the listed download categories.")
    validated = {}
    for category, value in folders.items():
        if not isinstance(value, str):
            raise ValueError("Enter a folder path for each download category.")
        if not value.strip():
            continue
        folder = Path(value.strip()).expanduser()
        if not folder.is_absolute():
            raise ValueError("Automatic download folders need full paths.")
        validated[category] = str(folder)
    return validated


def category_for(filename):
    suffix = Path(filename).suffix.lower()
    return next((category for category, extensions in EXTENSIONS.items() if suffix in extensions), "other")


def folder_for(filename, folders):
    return folders.get(category_for(filename))
