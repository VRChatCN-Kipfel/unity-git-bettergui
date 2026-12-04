#!/usr/bin/env bash
set -euo pipefail

project=$1
unity_version=$2
source_dir=$(git rev-parse --show-toplevel)
package_dir="$project/Packages/com.kf.gitui"

mkdir -p "$project/Assets/Editor" "$project/ProjectSettings" "$package_dir"
# Stage a copy of the exact committed UPM package inside the project's Packages folder.
git -C "$source_dir" archive HEAD package.json package.json.meta Editor Editor.meta Tests |
  tar -xf - -C "$package_dir"
cp "$source_dir/.github/ci/GitUiCiSmoke.cs" "$project/Assets/Editor/"
printf '%s\n' '{"name":"GitUi.Ci.Tests","references":["com.kf.gitui.editor","com.kf.gitui.Editor.Tests","com.spoiledcat.git"],"includePlatforms":["Editor"],"optionalUnityReferences":["TestAssemblies"]}' > "$project/Assets/Editor/GitUi.Ci.Tests.asmdef"
# The embedded API test assembly needs NUnit and UnityEngine.TestTools.
printf '{"dependencies":{"com.unity.test-framework":"1.4.6","com.unity.testtools.codecoverage":"1.2.6"}}\n' > "$project/Packages/manifest.json"
printf 'm_EditorVersion: %s\n' "$unity_version" > "$project/ProjectSettings/ProjectVersion.txt"
printf '/[Ll]ibrary/\n/[Tt]emp/\n/[Ll]ogs/\n/[Uu]serSettings/\n' > "$project/.gitignore"

# The integration checks open the host project as a real Git worktree.
git init --quiet --initial-branch=main "$project"
git -C "$project" -c core.autocrlf=false add -- .gitignore ProjectSettings/ProjectVersion.txt
git -C "$project" -c user.name='Unity CI' -c user.email='unity-ci@example.invalid' \
  -c commit.gpgsign=false -c core.hooksPath=.git/hooks commit --quiet -m 'Create synthetic Unity project'
git -C "$project" rev-parse --verify HEAD > /dev/null
