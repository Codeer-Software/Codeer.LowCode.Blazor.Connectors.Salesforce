public with sharing class Greeting {
    public class Request {
        @InvocableVariable(required=true)
        public String name;
    }

    @InvocableMethod(label='Greeting')
    public static List<String> run(List<Request> requests) {
        List<String> results = new List<String>();
        for (Request r : requests) {
            results.add('Hello, ' + r.name);
        }
        return results;
    }
}
