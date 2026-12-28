# shellcheck shell=bash disable=SC2034,SC2154 # a story: record.sh sources it, sets root and WORK, and reads OPEN, SETTINGS, LOAD, CROP
# The "CodeLens popup" feature of 1.1's showcase (website/Site/Showcase.cs): the classes that inherit one, and where a
# method is used, in a popup at the counts. eng/showcase/record.sh plays it, with 1.1.0's shell.

prepare() {
  local app="$WORK/src/Shapes"
  mkdir -p "$app/Shapes" "$app/Drawing"
  printf 'bin/\nobj/\n.codalus/\n' > "$app/.gitignore"
  cat > "$app/Shapes.slnx" << 'EOF'
<Solution>
  <Project Path="Drawing/Drawing.csproj" />
  <Project Path="Shapes/Shapes.csproj" />
</Solution>
EOF
  cat > "$app/Shapes/Shapes.csproj" << 'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
</Project>
EOF
  cat > "$app/Drawing/Drawing.csproj" << 'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net11.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="../Shapes/Shapes.csproj" />
  </ItemGroup>
</Project>
EOF
  cat > "$app/Shapes/Shape.cs" << 'EOF'
namespace Shapes;

public abstract class Shape
{
    public abstract double Area { get; }

    public string Describe() => $"{GetType().Name}: {Area:0.0}";
}
EOF
  printf 'namespace Shapes;\n\npublic sealed class Circle(double radius) : Shape\n{\n    public override double Area => Math.PI * radius * radius;\n}\n' > "$app/Shapes/Circle.cs"
  printf 'namespace Shapes;\n\npublic class Rectangle(double width, double height) : Shape\n{\n    public override double Area => width * height;\n}\n' > "$app/Shapes/Rectangle.cs"
  printf 'namespace Shapes;\n\npublic sealed class Triangle(double side, double height) : Shape\n{\n    public override double Area => side * height / 2;\n}\n' > "$app/Shapes/Triangle.cs"
  cat > "$app/Drawing/Program.cs" << 'EOF'
using Shapes;

Shape[] shapes = [new Circle(2), new Rectangle(3, 4), new Triangle(3, 5)];

foreach (var shape in shapes)
{
    Console.WriteLine(shape.Describe());
}

var largest = shapes.MaxBy(s => s.Area)!;
Console.WriteLine($"The largest is {largest.Describe()}");
EOF
  git -C "$app" init -q -b main
  git -C "$app" add .
  git -C "$app" -c user.name=Ada -c user.email=ada@example.com commit -qm "Shapes"
  OPEN=("$app/Shapes.slnx" --open "$app/Shapes/Shape.cs")
  LOAD=40
}

setup() {
  click 973 589; sleep 0.5; click 973 589   # the Error List and Output close
}

rest() { xdotool mousemove 640 520; }

story() {
  mark start
  sleep 1
  # Who inherits Shape.
  glide 640 520 175 174 24; sleep 0.3; xdotool click 1; sleep 2.2
  # Where Describe is used: a preview, and the line itself.
  xdotool key Escape; sleep 0.3
  glide 175 174 138 280 14; sleep 0.3; xdotool click 1; sleep 1.5
  glide 138 280 330 355 14; sleep 0.8
  mark still
  sleep 0.8; xdotool click 1; sleep 3.5
  mark end
}
