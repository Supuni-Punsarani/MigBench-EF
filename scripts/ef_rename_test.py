"""Scaffold a CLR property rename in throwaway projects and print the Up() method."""
import glob
import os
import re
import shutil
import subprocess
import sys

root = sys.argv[1]

CSPROJ = '''<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><Nullable>enable</Nullable><ImplicitUsings>enable</ImplicitUsings></PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Microsoft.EntityFrameworkCore.Design" Version="10.0.15" />
    <PackageReference Include="Microsoft.EntityFrameworkCore.SqlServer" Version="10.0.15" />
  </ItemGroup>
</Project>
'''
CODE = '''using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
public class Product {{ public int Id {{ get; set; }} {props} }}
public class Ctx(DbContextOptions<Ctx> o) : DbContext(o) {{ public DbSet<Product> Products => Set<Product>(); }}
public class F : IDesignTimeDbContextFactory<Ctx> {{
  public Ctx CreateDbContext(string[] a) => new(new DbContextOptionsBuilder<Ctx>().UseSqlServer("Server=unused;Database=x").Options); }}
public static class P {{ public static void Main() {{ }} }}
'''
S = 'public string? %s { get; set; }'
CASES = {
    'one property renamed': (S % 'FullName', S % 'Name'),
    'one renamed, one added of the same type': (S % 'FullName', S % 'Name' + ' ' + S % 'Nickname'),
    'renamed and length changed': ('[System.ComponentModel.DataAnnotations.MaxLength(100)] ' + S % 'FullName',
                                   '[System.ComponentModel.DataAnnotations.MaxLength(80)] ' + S % 'Name'),
}


def run(args, cwd):
    p = subprocess.run(args, cwd=cwd, capture_output=True, text=True)
    if p.returncode:
        raise SystemExit(p.stdout + p.stderr)


for number, (case, (before, after)) in enumerate(CASES.items(), 1):
    folder = os.path.join(root, 'case%d' % number)
    shutil.rmtree(folder, ignore_errors=True)
    os.makedirs(folder)
    open(os.path.join(folder, 'T.csproj'), 'w').write(CSPROJ)
    open(os.path.join(folder, 'Program.cs'), 'w').write(CODE.format(props=before))
    run(['dotnet', 'restore'], folder)
    for name, props in (('Init', before), ('Change', after)):
        open(os.path.join(folder, 'Program.cs'), 'w').write(CODE.format(props=props))
        run(['dotnet', 'ef', 'migrations', 'add', name], folder)
    text = open(glob.glob(folder + '/Migrations/*_Change.cs')[0], encoding='utf-8-sig').read()
    up = text[text.index('void Up'):text.index('void Down')]
    print('==', case, '->', ', '.join(re.findall(r'migrationBuilder\.(\w+)', up)))
