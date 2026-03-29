using System;

class Program
{
    static void Main()
    {
        Console.WriteLine("Démarrage du serveur...");
        MultiClientServer server = new MultiClientServer();
        server.Start();

        Console.WriteLine("Serveur arrêté.");
    }
}
