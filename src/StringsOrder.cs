using System;

namespace AIMeter
{
    internal static partial class L
    {
        /// <summary>Provider-ordering strings are registered after all shared translation dictionaries initialise.</summary>
        private static void RegisterOrderStrings()
        {
            string[] languages = { "it", "es", "fr", "de", "pt" };
            string[][] rows =
            {
                new[] { "Sort services", "Ordina i servizi", "Ordenar servicios", "Trier les services", "Dienste sortieren", "Ordenar serviços" },
                new[] { "The order of the cards in the panel, the desktop widget and the taskbar pill.", "L'ordine delle schede nel pannello, nel widget desktop e nella pillola della barra delle applicazioni.", "El orden de las tarjetas en el panel, el widget de escritorio y la píldora de la barra de tareas.", "L'ordre des cartes dans le panneau, le widget de bureau et la pastille de la barre des tâches.", "Die Reihenfolge der Karten im Panel, im Desktop-Widget und in der Taskleisten-Pille.", "A ordem dos cartões no painel, no widget de ambiente de trabalho e na pílula da barra de tarefas." },
                new[] { "Search by name", "Cerca per nome", "Buscar por nombre", "Rechercher par nom", "Nach Name suchen", "Pesquisar por nome" },
                new[] { "Name (A to Z)", "Nome (A a Z)", "Nombre (A a Z)", "Nom (A à Z)", "Name (A bis Z)", "Nome (A a Z)" },
                new[] { "Name (Z to A)", "Nome (Z a A)", "Nombre (Z a A)", "Nom (Z à A)", "Name (Z bis A)", "Nome (Z a A)" },
                new[] { "Usage (Most used)", "Utilizzo (più usato)", "Uso (más usado)", "Utilisation (plus utilisée)", "Nutzung (am häufigsten genutzt)", "Utilização (mais usada)" },
                new[] { "Usage (Least used)", "Utilizzo (meno usato)", "Uso (menos usado)", "Utilisation (moins utilisée)", "Nutzung (am wenigsten genutzt)", "Utilização (menos usada)" },
                new[] { "Manual", "Manuale", "Manual", "Manuel", "Manuell", "Manual" },
                new[] { "Drag the services to set their order.", "Trascina i servizi per impostarne l'ordine.", "Arrastra los servicios para establecer su orden.", "Faites glisser les services pour définir leur ordre.", "Ziehen Sie die Dienste, um ihre Reihenfolge festzulegen.", "Arraste os serviços para definir a ordem." },
            };
            foreach (string[] row in rows)
                for (int i = 0; i < languages.Length; i++) Register(languages[i], row[0], row[i + 1]);
        }
    }
}