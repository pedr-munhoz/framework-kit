// [EXCERPT: lines 12-20 of 42, around the change]
builder.Services.AddDbContext<CatalogueDbContext>(o =>
    o.UseNpgsql(builder.Configuration.GetConnectionString("Catalogue")));

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<AddBook>();
builder.Services.AddSingleton<PublicationYearRule>();

var app = builder.Build();

// [END EXCERPT]
