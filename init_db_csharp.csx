#!/usr/bin/env dotnet-script

#r "nuget: System.Data.SQLite, 1.0.118.0"

using System;
using System.Data.SQLite;
using System.IO;

var dbPath = @"c:\Proyectos\IntegraRH\src\IntegraRH.Web\bin\Release\publish\integrarh.db";
var schemaPath = @"c:\Proyectos\IntegraRH\database\schema_sqlite.sql";

try
{
    var schema = File.ReadAllText(schemaPath);
    
    using (var conn = new SQLiteConnection($"Data Source={dbPath};Version=3;"))
    {
        conn.Open();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = schema;
            cmd.ExecuteNonQuery();
        }
        conn.Close();
    }
    
    Console.WriteLine($"Database initialized at {dbPath}");
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Error: {ex.Message}");
    Environment.Exit(1);
}
