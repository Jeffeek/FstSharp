#!/bin/bash

set -euo pipefail

CYAN='\033[0;36m'
GREEN='\033[0;32m'
YELLOW='\033[0;33m'
RED='\033[0;31m'
GRAY='\033[0;90m'
WHITE='\033[0;37m'
NC='\033[0m'

# Separate assignment so set -e aborts if git fails or this isn't a repo.
REPO_ROOT="$(git rev-parse --show-toplevel)"
cd "$REPO_ROOT"

if [ -z "${1:-}" ]; then
    echo -e "${RED}Error: Version parameter is required${NC}"
    echo -e "${YELLOW}Usage: ./scripts/Release/Release.sh <version>${NC}"
    echo -e "${YELLOW}Examples: 1.0.0, 1.2.3-alpha, 0.1.0-preview.1${NC}"
    exit 1
fi

VERSION="$1"

echo -e "${CYAN}======================================${NC}"
echo -e "${CYAN}  FstSharp Release Script${NC}"
echo -e "${CYAN}======================================${NC}"
echo ""

if ! [[ "$VERSION" =~ ^([0-9]+)\.([0-9]+)\.([0-9]+)(-[a-zA-Z0-9.]+)?$ ]]; then
    echo -e "${RED}Error: Invalid version format. Expected: X.Y.Z or X.Y.Z-prerelease${NC}"
    echo -e "${YELLOW}Examples: 1.0.0, 1.2.3-alpha, 0.1.0-preview.1${NC}"
    exit 1
fi

MAJOR="${BASH_REMATCH[1]}"
MINOR="${BASH_REMATCH[2]}"
PATCH="${BASH_REMATCH[3]}"
CORE="$MAJOR.$MINOR.$PATCH"

# Package validation restores the baseline package from nuget.org on every restore, so the baseline must already be
# published. Use the newest stable version below this release, and commit it right before tagging.
CSPROJ="src/FstSharp/FstSharp.csproj"
BASELINE_PATTERN='<PackageValidationBaselineVersion>[^<]*</PackageValidationBaselineVersion>'
CURRENT_BASELINE="$(sed -n 's:.*<PackageValidationBaselineVersion>\([^<]*\)</PackageValidationBaselineVersion>.*:\1:p' "$CSPROJ")"
if [ -z "$CURRENT_BASELINE" ]; then
    echo -e "${RED}Error: No PackageValidationBaselineVersion found in $CSPROJ${NC}"
    exit 1
fi

if ! NUGET_INDEX="$(curl -fsSL https://api.nuget.org/v3-flatcontainer/fstsharp/index.json)"; then
    echo -e "${RED}Error: Could not read the published FstSharp versions from nuget.org${NC}"
    exit 1
fi

# Stable versions only, strictly below this release's X.Y.Z (so a prerelease of X.Y.Z also uses the last stable).
BASELINE="$(grep -oE '"[0-9]+\.[0-9]+\.[0-9]+"' <<< "$NUGET_INDEX" | tr -d '"' | while read -r v; do
    if [ "$v" != "$CORE" ] && [ "$(printf '%s\n%s\n' "$v" "$CORE" | sort -V | head -n 1)" = "$v" ]; then
        echo "$v"
    fi
done | sort -V | tail -n 1 || true)"
if [ -z "$BASELINE" ]; then
    echo -e "${RED}Error: No stable FstSharp below $CORE is published on nuget.org, so there is no package validation baseline${NC}"
    exit 1
fi

UPDATE_BASELINE=false
if [ "$BASELINE" != "$CURRENT_BASELINE" ]; then
    UPDATE_BASELINE=true
fi

BRANCH_NAME="release/$MAJOR.$MINOR.x"
TAG_NAME="v$VERSION"

echo -e "${GREEN}Version:        $VERSION${NC}"
echo -e "${GREEN}Branch Pattern: $BRANCH_NAME (all $MAJOR.$MINOR.* patches share this branch)${NC}"
echo -e "${GREEN}Tag:            $TAG_NAME${NC}"
echo -e "${GREEN}API baseline:   $BASELINE$([ "$UPDATE_BASELINE" = true ] && echo " (was $CURRENT_BASELINE)")${NC}"
echo ""

echo -e "${YELLOW}Checking for uncommitted changes...${NC}"
GIT_STATUS="$(git status --porcelain)"
if [ -n "$GIT_STATUS" ]; then
    echo -e "${RED}Error: You have uncommitted changes. Commit or stash them first.${NC}"
    echo ""
    git status --short
    exit 1
fi

echo -e "${YELLOW}Fetching latest changes from remote...${NC}"
git fetch origin --tags

# Check the tag before switching branches, so a rejected release leaves you where you started.
if [ -n "$(git tag --list "$TAG_NAME")" ] || git ls-remote --exit-code --tags origin "refs/tags/$TAG_NAME" >/dev/null 2>&1; then
    echo -e "${RED}Error: Tag '$TAG_NAME' already exists!${NC}"
    echo -e "${YELLOW}If you want to re-release, delete the tag first:${NC}"
    echo -e "${YELLOW}  git tag -d $TAG_NAME${NC}"
    echo -e "${YELLOW}  git push origin :refs/tags/$TAG_NAME${NC}"
    exit 1
fi

if [ -n "$(git branch --list "$BRANCH_NAME")" ]; then
    echo -e "${YELLOW}Branch '$BRANCH_NAME' already exists locally. Switching to it...${NC}"
    git checkout "$BRANCH_NAME"
elif [ -n "$(git branch -r --list "origin/$BRANCH_NAME")" ]; then
    echo -e "${YELLOW}Branch '$BRANCH_NAME' exists on remote. Checking it out...${NC}"
    git checkout -b "$BRANCH_NAME" "origin/$BRANCH_NAME"
else
    echo -e "${YELLOW}Creating new branch '$BRANCH_NAME' from current branch...${NC}"
    git checkout -b "$BRANCH_NAME"
fi

echo ""
echo -e "${YELLOW}Building and running unit tests locally before tagging...${NC}"
# The csproj may still name an unpublished baseline until the commit below, so build against the chosen one.
dotnet build -c Release --nologo -v quiet -p:PackageValidationBaselineVersion="$BASELINE"
dotnet test -c Release --no-build --project tests/FstSharp.Tests -p:PackageValidationBaselineVersion="$BASELINE"

echo ""
echo -e "${CYAN}======================================${NC}"
echo -e "${CYAN}  Release Information${NC}"
echo -e "${CYAN}======================================${NC}"
echo ""

COMMIT_HASH=$(git rev-parse --short HEAD)
COMMIT_HASH_FULL=$(git rev-parse HEAD)
COMMIT_AUTHOR=$(git log -1 --format='%an <%ae>')
COMMIT_DATE=$(git log -1 --format='%ci')
COMMIT_MESSAGE=$(git log -1 --format='%s')
COMMIT_BODY=$(git log -1 --format='%b')
CURRENT_BRANCH=$(git branch --show-current)
REMOTE_URL=$(git config --get remote.origin.url)

echo -e "${YELLOW}Version:        ${WHITE}$VERSION${NC}"
echo -e "${YELLOW}Tag:            ${WHITE}$TAG_NAME${NC}"
echo -e "${YELLOW}Branch:         ${WHITE}$BRANCH_NAME${NC}"
echo -e "${YELLOW}Current Branch: ${WHITE}$CURRENT_BRANCH${NC}"
echo ""
echo -e "${YELLOW}Commit Hash:    ${GRAY}$COMMIT_HASH ($COMMIT_HASH_FULL)${NC}"
echo -e "${YELLOW}Commit Author:  ${WHITE}$COMMIT_AUTHOR${NC}"
echo -e "${YELLOW}Commit Date:    ${WHITE}$COMMIT_DATE${NC}"
echo ""
echo -e "${YELLOW}Commit Message:${NC}"
echo -e "${WHITE}  $COMMIT_MESSAGE${NC}"
if [ -n "${COMMIT_BODY//[[:space:]]/}" ]; then
    echo ""
    echo -e "${YELLOW}Commit Body:${NC}"
    echo "$COMMIT_BODY" | while IFS= read -r line; do
        echo -e "${GRAY}  $line${NC}"
    done
fi

echo ""
echo -e "${YELLOW}Repository:     ${WHITE}$REMOTE_URL${NC}"
echo ""
echo -e "${CYAN}======================================${NC}"
echo ""

echo -e "${YELLOW}This will:${NC}"
if [ "$UPDATE_BASELINE" = true ]; then
    echo -e "${GRAY}  1. Commit PackageValidationBaselineVersion $CURRENT_BASELINE -> $BASELINE on top of $COMMIT_HASH, and create tag '$TAG_NAME' on that commit${NC}"
else
    echo -e "${GRAY}  1. Create tag '$TAG_NAME' on commit $COMMIT_HASH${NC}"
fi
echo -e "${GRAY}  2. Push branch '$BRANCH_NAME' to origin${NC}"
echo -e "${GRAY}  3. Push tag '$TAG_NAME' to origin${NC}"
echo -e "${GRAY}  4. Trigger the GitHub Actions release workflow (build, test, pack)${NC}"
echo -e "${GRAY}  5. Publish FstSharp $VERSION to nuget.org${NC}"
echo ""

echo -ne "${YELLOW}Do you want to proceed with the release? ${CYAN}[y/N]: ${NC}"
read -r CONFIRMATION

if [ "$CONFIRMATION" != "y" ] && [ "$CONFIRMATION" != "Y" ]; then
    echo ""
    echo -e "${YELLOW}Release cancelled by user.${NC}"
    echo ""
    exit 0
fi

echo ""
echo -e "${YELLOW}Creating tag '$TAG_NAME'...${NC}"
if [ "$UPDATE_BASELINE" = true ]; then
    echo -e "${YELLOW}Setting the package validation baseline to $BASELINE...${NC}"
    # -i.bak works with both GNU and BSD sed.
    sed -i.bak "s:$BASELINE_PATTERN:<PackageValidationBaselineVersion>$BASELINE</PackageValidationBaselineVersion>:" "$CSPROJ"
    rm "$CSPROJ.bak"
    git add "$CSPROJ"
    git commit -m "Set package validation baseline to $BASELINE"
fi

git tag -a "$TAG_NAME" -m "Release $VERSION"

echo -e "${YELLOW}Pushing branch '$BRANCH_NAME' to origin...${NC}"
git push -u origin "$BRANCH_NAME"

echo -e "${YELLOW}Pushing tag '$TAG_NAME' to origin...${NC}"
git push origin "$TAG_NAME"

echo ""
echo -e "${GREEN}======================================${NC}"
echo -e "${GREEN}  Release process completed!${NC}"
echo -e "${GREEN}======================================${NC}"
echo ""
echo -e "${GREEN}Branch '$BRANCH_NAME' and tag '$TAG_NAME' have been pushed to origin.${NC}"
echo -e "${GREEN}The GitHub Actions workflow will now build, test and publish the package.${NC}"
echo ""
echo -e "${YELLOW}Monitor the workflow at:${NC}"
echo -e "${CYAN}  https://github.com/Jeffeek/FstSharp/actions${NC}"
echo ""
