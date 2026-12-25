#!/usr/bin/env bash
# The last step of release.yml and package-release.yml: makes the release on GitHub. Runs in the checkout of the
# repository that is released, with these variables:
#   CHANNEL   release or preview        VERSION  1.2.0 or 1.2.0-preview.3      TITLE  name before the version
#   FILES     folder with the files     POINTER  the one of them that XRCade reads to find updates
#   COMMIT    what was built            NOTES    file with the notes, or empty for notes by GitHub
#   DRAFT     true keeps a release as a draft        BRANCH   where releases are committed, main without it
# A release commits changed files (the version set by set-version.ps1) and pushes them with the tag. A preview changes
# nothing in the repository. Its pointer is copied to the pre-release "preview", which has always the same address.
set -euo pipefail
: "${CHANNEL:?}" "${VERSION:?}" "${TITLE:?}" "${FILES:?}" "${POINTER:?}" "${COMMIT:?}" "${GITHUB_REPOSITORY:?}"
export GH_REPO=$GITHUB_REPOSITORY
tag=v$VERSION
kept_previews=10

notes=(--generate-notes)
if [ -n "${NOTES:-}" ] && grep -q '[^[:space:]]' "$NOTES"; then
	notes=(--notes-file "$NOTES")
else
	last=$(gh release list --exclude-drafts --exclude-pre-releases --limit 1 --json tagName --jq '.[].tagName')
	[ -z "$last" ] || notes+=(--notes-start-tag "$last")
fi

case $CHANNEL in
release)
	# The tag is there after a push by hand, and when this step is run again.
	if ! git ls-remote --exit-code origin "refs/tags/$tag" > /dev/null; then
		git config user.name 'github-actions[bot]'
		git config user.email '41898282+github-actions[bot]@users.noreply.github.com'
		refs=("refs/tags/$tag")
		if ! git diff --quiet; then
			git commit --quiet --all --message "chore: release $VERSION"
			refs+=("HEAD:refs/heads/${BRANCH:-main}")
		fi
		git tag "$tag"
		git push --atomic origin "${refs[@]}" || {
			echo "::error::The version could not be pushed. Either the branch has new commits, then start the release again, or it is protected, then set the version in a pull request first."
			exit 1
		}
	fi
	draft=()
	[ "${DRAFT:-false}" != true ] || draft=(--draft)
	gh release create "$tag" "$FILES"/* --verify-tag --title "$TITLE $VERSION" "${notes[@]}" "${draft[@]}"
	;;
preview)
	if ! gh release create "$tag" "$FILES"/* --target "$COMMIT" --prerelease --latest=false --title "$TITLE $VERSION" "${notes[@]}"; then
		# GitHub refuses a tag on an older commit when the workflows were changed since. The newer commit gets a preview of its own.
		newest=$(git ls-remote origin "refs/heads/${BRANCH:-main}" | cut -f1)
		[ -n "$newest" ] && [ "$newest" != "$COMMIT" ] || exit 1
		echo "::warning::No preview of $COMMIT, there is a newer commit already"
		exit 0
	fi
	if gh release view preview > /dev/null 2>&1; then
		gh release upload preview "$FILES/$POINTER" --clobber
	else
		gh release create preview "$FILES/$POINTER" --target "$COMMIT" --prerelease --latest=false --title 'Preview channel' \
			--notes 'XRCade looks here for the newest preview. Do not delete it. The previews themselves are the releases with "preview" in the version.'
	fi
	gh release list --limit 200 --json tagName,createdAt,isPrerelease \
		--jq "[.[] | select(.isPrerelease and (.tagName | test(\"^v[0-9.]+-preview[.][0-9]+\$\")))] | sort_by(.createdAt) | reverse | .[$kept_previews:][].tagName" |
		while read -r old; do gh release delete "$old" --cleanup-tag --yes; done
	;;
*)
	echo "::error::There is no channel $CHANNEL"
	exit 1
	;;
esac
echo "Published [$TITLE $VERSION]($GITHUB_SERVER_URL/$GITHUB_REPOSITORY/releases) as $CHANNEL" >> "$GITHUB_STEP_SUMMARY"
