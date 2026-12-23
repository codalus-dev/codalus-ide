using Shared.Models;

namespace Shared;

public static class Greeter
{
    public static string Greet(Person person) => $"Hello, {person.Name}!";
}
