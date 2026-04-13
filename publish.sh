#!/bin/bash

# Get list of projects in the solution (folders with .csproj)
mapfile -t Projects < <(find . -maxdepth 2 -name "*.csproj" -exec dirname {} \; | sed 's|^\./||')

# Project selection menu
SelectedProject=$(zenity --list \
    --title="Select Project" \
    --text="Choose a project:" \
    --column="Projects" "All" "${Projects[@]}" \
    --height=400 --width=400)

[ -z "$SelectedProject" ] && exit 1

# Action selection menu
Action=$(zenity --list \
    --title="Select Action" \
    --text="Choose an action:" \
    --column="Action" "Build" "Clean" \
    --height=400 --width=400)

[ -z "$Action" ] && exit 1

# Platform selection menu (only if building)
if [ "$Action" == "Build" ]; then
    Platform=$(zenity --list \
        --title="Select Platform" \
        --text="Choose the platform to build for:" \
        --column="Platform" "Both" "Linux x64" "Windows x86" \
        --height=400 --width=400)

    [ -z "$Platform" ] && exit 1
fi

# Determine target projects
if [ "$SelectedProject" == "All" ]; then
    TargetProjects=("${Projects[@]}")
else
    TargetProjects=("$SelectedProject")
fi

echo -e "=== Cleaning projects ===\n"

# Clean all solutions
echo -e "Cleaning all solutions..."
for proj in "${Projects[@]}"; do
    echo -e "\n--- Cleaning project: $proj ---\n"
    dotnet clean ./$proj.sln --verbosity m
    dotnet clean ./$proj.sln --verbosity m --configuration Release
done

# Clean bin and obj folders (except Pusher)
echo -e "Cleaning bin and obj folders (excluding Pusher)...\n"
find . -type d -not -path "./Pusher/*" -name "bin" -exec rm -r {} +
find . -type d -not -path "./Pusher/*" -name "obj" -exec rm -r {} +

echo -e "\n=== Finished cleaning ===\n"

# Loop over target projects for build
if [ "$Action" == "Build" ]; then
    for proj in "${TargetProjects[@]}"; do
        echo -e "\n=== Building project: $proj ===\n"

        ProjectCsproj="./$proj/$proj.csproj"
        LinuxPath="./$proj/bin/Publish/linux-x64"
        WindowsPath="./$proj/bin/Publish/win-x86"

        case "$Platform" in
        "Both")
            echo -e "Building for Linux x64...\n"
            dotnet publish $ProjectCsproj --self-contained --runtime linux-x64 --verbosity m --output $LinuxPath

            echo -e "Building for Windows x86...\n"
            dotnet publish $ProjectCsproj --self-contained --runtime win-x86 --verbosity m --output $WindowsPath
            ;;
        "Linux x64")
            echo -e "Building for Linux x64...\n"
            dotnet publish $ProjectCsproj --self-contained --runtime linux-x64 --verbosity m --output $LinuxPath
            ;;
        "Windows x86")
            echo -e "Building for Windows x86...\n"
            dotnet publish $ProjectCsproj --self-contained --runtime win-x86 --verbosity m --output $WindowsPath
            ;;
        esac

        echo -e "\n=== Finished project: $proj ===\n"
    done
fi

# Final message
if [ "$Action" == "Build" ]; then
    zenity --info --text="Selected project(s) build completed!"
else
    zenity --info --text="Selected project(s) cleaned successfully!"
fi
